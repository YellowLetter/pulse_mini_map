using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Rendering;

internal sealed class PulseProjectionMarker
{
	public GameObject Target;
	public Vector3 Position;

	public PulseProjectionMarker( GameObject target, Vector3 position )
	{
		Target = target;
		Position = position;
	}
}

internal sealed class PulseDotBatch
{
	private const int DotsPerMesh = 64;
	private static readonly Vector3[] Directions = new Vector3[] { Vector3.Up, Vector3.Down,
		Vector3.Forward, Vector3.Left, Vector3.Backward, Vector3.Right };
	private static readonly int[] Faces = new int[] { 0, 2, 3, 0, 3, 4, 0, 4, 5, 0, 5, 2,
		1, 3, 2, 1, 4, 3, 1, 5, 4, 1, 2, 5 };

	private readonly List<Vector4> _points = new List<Vector4>();
	private readonly List<Model> _meshes = new List<Model>();
	private readonly bool _cacheMesh;
	private int _built;
	private int _tailCount;
	private Model _tail;
	private RealTimeSince _timeSinceTail;
	public int Count => _points.Count;

	public PulseDotBatch( bool cacheMesh = false )
	{
		_cacheMesh = cacheMesh;
	}

	public void Add( Vector3 point, float radius )
	{
		_points.Add( new Vector4( point.x, point.y, point.z, radius ) );
	}

	public void Clear()
	{
		_points.Clear();
		_meshes.Clear();
		_built = 0;
		_tailCount = 0;
		_tail = null;
	}

	public void Draw( CommandList commands, Model model, Material material, Vector3 center, Rotation rotation, float scale, Color color, float intensity, bool overlay )
	{
		if ( _points.Count == 0 )
			return;

		var attributes = new RenderAttributes();
		attributes.Set( "PulseColor", new Vector4( ToLinear( color.r ) * intensity, ToLinear( color.g ) * intensity,
			ToLinear( color.b ) * intensity, 1f ) );
		attributes.SetCombo( "D_NO_ZTEST", overlay ? 1 : 0 );
		if ( !_cacheMesh )
		{
			foreach ( var point in _points )
			{
				var position = center + rotation * (new Vector3( point.x, point.y, point.z ) * scale);
				commands.DrawModel( model, new Transform( position, rotation, Vector3.One * point.w ), attributes );
			}
			return;
		}

		// Build each completed group once. Refresh the unfinished group as the scan progresses.
		if ( _points.Count - _built >= DotsPerMesh )
		{
			_meshes.Add( BuildMesh( material, _built, DotsPerMesh, scale ) );
			_built += DotsPerMesh;
			_tailCount = 0;
			_tail = null;
		}
		int remaining = _points.Count - _built;
		if ( remaining > 0 && remaining < DotsPerMesh && remaining != _tailCount && (_tail is null || _timeSinceTail > 0.1f) )
		{
			_tail = BuildMesh( material, _built, remaining, scale );
			_tailCount = remaining;
			_timeSinceTail = 0f;
		}

		var transform = new Transform( center, rotation );
		foreach ( var mesh in _meshes )
			commands.DrawModel( mesh, transform, attributes );
		if ( _tail.IsValid() )
			commands.DrawModel( _tail, transform, attributes );
	}

	private Model BuildMesh( Material material, int start, int count, float scale )
	{
		var vertices = new List<Vertex>();
		var indices = new List<int>();
		for ( int i = 0; i < count; i++ )
		{
			var point = _points[start + i];
			var position = new Vector3( point.x, point.y, point.z ) * scale;
			var offset = vertices.Count;
			foreach ( var direction in Directions )
				vertices.Add( new Vertex( position + direction * point.w ) );
			foreach ( var face in Faces )
				indices.Add( offset + face );
		}

		var mesh = new Mesh( material ) { Bounds = new BBox( -Vector3.One * 10f, Vector3.One * 10f ) };
		mesh.CreateVertexBuffer<Vertex>( vertices.Count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		return Model.Builder.AddMesh( mesh ).Create();
	}

	private static float ToLinear( float channel ) =>
		channel <= 0.04045f ? channel / 12.92f : MathF.Pow( (channel + 0.055f) / 1.055f, 2.4f );
}
