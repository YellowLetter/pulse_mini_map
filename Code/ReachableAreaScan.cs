using System;
using System.Collections.Generic;
using Sandbox;

namespace PulseMiniMap;

internal sealed class ReachableAreaScan
{
	private const int MaxTracesPerFrame = 96;
	private const int MaxStepsPerFrame = MaxTracesPerFrame * 4;
	private const float ProbeRadius = 2f;
	private const float HitCellSize = 4f;
	private const float MinimumDotSpacing = 24f;

	private static readonly Vector3[] Directions =
	[
		Vector3.Forward, Vector3.Backward,
		Vector3.Left, Vector3.Right,
		Vector3.Up, Vector3.Down,
		Vector3.Forward + Vector3.Left, Vector3.Forward + Vector3.Right,
		Vector3.Backward + Vector3.Left, Vector3.Backward + Vector3.Right
	];

	private const int AxisDirectionCount = 6;

	private readonly Queue<Vector3> _frontier = new();
	private readonly HashSet<Vector3> _reached = new();
	private readonly HashSet<GameObject> _hitObjects = new();
	private readonly HashSet<GameObject> _detectedObjects = new();
	private readonly HashSet<(Vector3 Cell, int Axis)> _axisEdges = new();
	private readonly Queue<(Vector3 Start, Vector3 End)> _surfaceSamples = new();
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
	public bool IsScanning => _frontier.Count > 0 || _surfaceSamples.Count > 0;

	public void Start( Vector3 origin, float range, float spacing )
	{
		Clear();
		_origin = origin;
		Range = range;
		_rangeSquared = range * range;
		_spacing = spacing;
		_reached.Add( Vector3.Zero );
		_frontier.Enqueue( Vector3.Zero );
		HasStarted = true;
	}

	public void Clear()
	{
		_frontier.Clear();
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
			var sampleSurface = _surfaceSamples.Count > 0 && (_frontier.Count == 0 || step % 4 == 3);
			if ( sampleSurface ? TraceSurface( trace ) : AdvanceProbe( travelTrace ) )
				traces++;
		}
	}

	private bool AdvanceProbe( SceneTrace trace )
	{
		var cell = _frontier.Peek();
		var directionIndex = _nextDirection++;
		if ( _nextDirection == Directions.Length )
		{
			_frontier.Dequeue();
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
			var edge = (directionIndex % 2 == 0 ? cell : adjacent, directionIndex / 2);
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
			_frontier.Enqueue( adjacent );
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
				_surfaceSamples.Enqueue( (start, target + offset) );
			}
		}
	}

	private bool TraceSurface( SceneTrace trace )
	{
		var sample = _surfaceSamples.Dequeue();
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
		_displayCells ??= new();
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
			if ( _displayCells.TryGetValue( adjacent, out var neighbor )
				&& (neighbor - point).LengthSquared < MinimumDotSpacing * MinimumDotSpacing )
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
