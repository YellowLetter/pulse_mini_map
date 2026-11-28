using System;
using System.Collections.Generic;
using Sandbox;

internal sealed class PulseReachableAreaScan
{
	private const int MaxTracesPerFrame = 96;
	private const int MaxStepsPerFrame = MaxTracesPerFrame * 4;
	private const float ProbeRadius = 2f;
	private const float HitCellSize = 4f;
	private const float MinimumDotSpacing = 24f;

	private static readonly Vector3[] Directions = new Vector3[]
	{
		Vector3.Forward, Vector3.Backward,
		Vector3.Left, Vector3.Right,
		Vector3.Up, Vector3.Down,
		Vector3.Forward + Vector3.Left, Vector3.Forward + Vector3.Right,
		Vector3.Backward + Vector3.Left, Vector3.Backward + Vector3.Right
	};

	private const int AxisDirectionCount = 6;

	private readonly List<Vector3> _frontier = new List<Vector3>();
	private readonly HashSet<Vector3> _reached = new();
	private readonly HashSet<GameObject> _hitObjects = new();
	private readonly HashSet<GameObject> _detectedObjects = new();
	private readonly HashSet<Vector4> _axisEdges = new HashSet<Vector4>();
	private readonly List<PulseSurfaceSample> _surfaceSamples = new List<PulseSurfaceSample>();
	private int _frontierHead;
	private int _sampleHead;
	private readonly HashSet<Vector3> _pointCells = new();
	private readonly List<Vector3> _points = new();
	private Dictionary<Vector3, Vector3> _displayCells;
	private Vector3 _origin;
	private float _spacing;
	private float _rangeSquared;
	private int _nextDirection;

	public float Range { get; private set; }
	public Vector3 Origin => _origin;
	public IReadOnlyList<Vector3> Points => _points;
	public bool HasStarted { get; private set; }
	public bool IsScanning => _frontierHead < _frontier.Count || _sampleHead < _surfaceSamples.Count;

	public void Start( Vector3 origin, float range, float spacing )
	{
		Clear();
		_origin = origin;
		Range = range;
		_rangeSquared = range * range;
		_spacing = spacing;
		_reached.Add( Vector3.Zero );
		_frontier.Add( Vector3.Zero );
		HasStarted = true;
	}

	public void Clear()
	{
		_frontier.Clear();
		_frontierHead = 0;
		_sampleHead = 0;
		_reached.Clear();
		_hitObjects.Clear();
		_detectedObjects.Clear();
		_axisEdges.Clear();
		_surfaceSamples.Clear();
		_pointCells.Clear();
		_displayCells?.Clear();
		_points.Clear();
		_nextDirection = 0;
		HasStarted = false;
	}

	public bool HasDetected( GameObject target ) => _detectedObjects.Contains( target );

	public void Detect( SceneTrace trace, GameObject target, Vector3 position )
	{
		var offset = position - _origin;
		if ( HasDetected( target ) || offset.LengthSquared > _rangeSquared )
			return;

		if ( _hitObjects.Contains( target ) || HasClearPathFromProbe( trace, target, position, offset ) )
			_detectedObjects.Add( target );
	}

	private bool HasClearPathFromProbe( SceneTrace trace, GameObject target, Vector3 position, Vector3 offset )
	{
		var gridPosition = offset / _spacing;
		var nearestCell = new Vector3( MathF.Round( gridPosition.x ), MathF.Round( gridPosition.y ), MathF.Round( gridPosition.z ) );

		// Non-solid targets can be picked up by a nearby probe through an unobstructed path.
		for ( var z = -1; z <= 1; z++ )
		for ( var y = -1; y <= 1; y++ )
		for ( var x = -1; x <= 1; x++ )
		{
			var cell = nearestCell + new Vector3( x, y, z );
			if ( (cell - gridPosition).LengthSquared > 1f || !_reached.Contains( cell ) )
				continue;

			var start = _origin + cell * _spacing;
			if ( (position - start).LengthSquared < 0.01f )
				return true;

			var hit = trace.FromTo( start, position ).Run();
			if ( !hit.StartedSolid && (!hit.Hit || hit.GameObject == target ||
				(hit.GameObject.IsValid() && target.IsDescendant( hit.GameObject ))) )
				return true;
		}

		return false;
	}

	public void Advance( SceneTrace trace )
	{
		var travelTrace = trace.Radius( ProbeRadius );
		var traces = 0;
		for ( var step = 0; step < MaxStepsPerFrame && traces < MaxTracesPerFrame && IsScanning; step++ )
		{
			// Keep exploring while filling in the surfaces that have already been found.
			var sampleSurface = _sampleHead < _surfaceSamples.Count && (_frontierHead == _frontier.Count || step % 4 == 3);
			if ( sampleSurface ? TraceSurface( trace ) : AdvanceProbe( travelTrace ) )
				traces++;
		}

		if ( _frontierHead >= 1024 )
		{
			_frontier.RemoveRange( 0, _frontierHead );
			_frontierHead = 0;
		}
		if ( _sampleHead >= 1024 )
		{
			_surfaceSamples.RemoveRange( 0, _sampleHead );
			_sampleHead = 0;
		}
	}

	private bool AdvanceProbe( SceneTrace trace )
	{
		var cell = _frontier[_frontierHead];
		var directionIndex = _nextDirection++;
		if ( _nextDirection == Directions.Length )
		{
			_frontierHead++;
			_nextDirection = 0;
		}

		var direction = Directions[directionIndex];
		var adjacent = cell + direction;
		var start = cell * _spacing;
		var destination = adjacent * _spacing;
		var isAxis = directionIndex < AxisDirectionCount;
		var canReachCell = destination.LengthSquared <= _rangeSquared;
		if ( isAxis )
		{
			// The same shared axis edge is reachable from either end. Trace it once.
			var edgeCell = directionIndex % 2 == 0 ? cell : adjacent;
			var edge = new Vector4( edgeCell.x, edgeCell.y, edgeCell.z, directionIndex / 2 );
			if ( !_axisEdges.Add( edge ) )
				return false;
		}
		else if ( !canReachCell || _reached.Contains( adjacent ) )
		{
			// Diagonals help probes pass through doorways that fall between the main grid lines.
			return false;
		}

		var end = LimitToRange( start, destination );
		if ( (end - start).LengthSquared < 0.01f )
			return false;

		var hit = trace.FromTo( _origin + start, _origin + end ).Run();
		if ( hit.StartedSolid )
			return true;

		if ( hit.Hit )
		{
			RecordHitObject( hit.GameObject );
			if ( isAxis && AddPoint( hit.HitPosition ) )
				QueueSurfaceSamples( start, hit.HitPosition - _origin, direction );
		}
		else if ( canReachCell && _reached.Add( adjacent ) )
		{
			_frontier.Add( adjacent );
		}

		return true;
	}

	private void QueueSurfaceSamples( Vector3 start, Vector3 hit, Vector3 direction )
	{
		var right = direction.x != 0f ? Vector3.Left : Vector3.Forward;
		var up = direction.z != 0f ? Vector3.Left : Vector3.Up;
		var target = hit + direction * (_spacing * 0.2f);
		for ( var y = -1; y <= 1; y++ )
		{
			for ( var x = -1; x <= 1; x++ )
			{
				if ( x == 0 && y == 0 )
					continue;

				var offset = (right * x + up * y) * (_spacing / 3f);
				_surfaceSamples.Add( new PulseSurfaceSample( start, target + offset ) );
			}
		}
	}

	private bool TraceSurface( SceneTrace trace )
	{
		var sample = _surfaceSamples[_sampleHead++];
		var end = LimitToRange( sample.Start, sample.End );
		if ( (end - sample.Start).LengthSquared < 0.01f )
			return false;

		var hit = trace.FromTo( _origin + sample.Start, _origin + end ).Run();
		if ( hit.Hit && !hit.StartedSolid )
		{
			RecordHitObject( hit.GameObject );
			AddPoint( hit.HitPosition );
		}

		return true;
	}

	private void RecordHitObject( GameObject hit )
	{
		for ( var go = hit; go.IsValid() && go != go.Scene; go = go.Parent )
		{
			if ( !_hitObjects.Add( go ) )
				break;
		}
	}

	private bool AddPoint( Vector3 worldPoint )
	{
		var point = worldPoint - _origin;
		if ( point.LengthSquared > _rangeSquared )
			return false;

		var cell = new Vector3(
			MathF.Round( point.x / HitCellSize ),
			MathF.Round( point.y / HitCellSize ),
			MathF.Round( point.z / HitCellSize ) );
		if ( !_pointCells.Add( cell ) )
			return false;

		AddDisplayPoint( point );
		return true;
	}

	private void AddDisplayPoint( Vector3 point )
	{
		_displayCells ??= new Dictionary<Vector3, Vector3>();
		var cell = new Vector3(
			MathF.Floor( point.x / MinimumDotSpacing ),
			MathF.Floor( point.y / MinimumDotSpacing ),
			MathF.Floor( point.z / MinimumDotSpacing ) );
		if ( _displayCells.ContainsKey( cell ) )
			return;

		// Dots on opposite sides of a cell boundary can still be close to each other.
		for ( var z = -1; z <= 1; z++ )
		for ( var y = -1; y <= 1; y++ )
		for ( var x = -1; x <= 1; x++ )
		{
			var adjacent = cell + new Vector3( x, y, z );
			if ( _displayCells.ContainsKey( adjacent )
				&& (_displayCells[adjacent] - point).LengthSquared < MinimumDotSpacing * MinimumDotSpacing )
				return;
		}

		_displayCells.Add( cell, point );
		_points.Add( point );
	}

	private Vector3 LimitToRange( Vector3 start, Vector3 end )
	{
		if ( end.LengthSquared <= _rangeSquared )
			return end;

		var delta = end - start;
		var along = start.Dot( delta );
		var discriminant = along * along + delta.LengthSquared * (_rangeSquared - start.LengthSquared);
		var fraction = (-along + MathF.Sqrt( MathF.Max( 0f, discriminant ) )) / delta.LengthSquared;
		return start + delta * Math.Clamp( fraction, 0f, 1f );
	}
}

internal sealed class PulseSurfaceSample
{
	public Vector3 Start;
	public Vector3 End;

	public PulseSurfaceSample( Vector3 start, Vector3 end )
	{
		Start = start;
		End = end;
	}
}
