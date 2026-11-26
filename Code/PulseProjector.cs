using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Npcs;
using Sandbox.Rendering;

namespace PulseMiniMap;

[Title( "Pulse Projector" )]
public sealed partial class PulseProjector : BaseSandboxWeapon
{
	private const int DrawBatchSize = 4096;
	private const string ProjectionShader = "shaders/pulse_projection.shader";
	private const float ProjectionRadius = 9f;
	private const float DotRadius = 0.07f;
	private const float MarkerRadius = 0.25f;
	private const float EntityRefreshInterval = 0.25f;
	private const float SharedScanDistance = 384f;
	private const string RightHandIk = "hand_right";
	private const float MinProbeSpacing = 32f;
	private const float MaxProbeSpacing = 96f;

	[Property, Group( "Scan" ), Range( PulseScanSettings.MinDistance, PulseScanSettings.MaxDistance )]
	[Description( "Default scan radius in world units until the player sets a distance in the spawn menu." )]
	public float ScanRange { get; set; } = PulseScanSettings.DefaultDistance;

	[Property, Group( "Scan" ), Range( MinProbeSpacing, MaxProbeSpacing )]
	[Description( "Distance between probes. Smaller values can find tighter openings and take longer to scan." )]
	public float ProbeSpacing { get; set; } = 64f;

	private ReachableAreaScan _scan;
	private Transform[] _instances;
	[Sync] private Rotation MapOrbit { get; set; } = Rotation.Identity;
	[Sync] private Vector2 MapPan { get; set; }
	private CameraComponent _camera;
	private CommandList _commands;
	private Stage _projectionStage;
	private static Model _dotModel;
	private static ProjectionColors _worldColors;
	private static ProjectionColors _overlayColors;
	private readonly HashSet<GameObject> _entities = new();
	private RealTimeSince _timeSinceEntityRefresh;
	private PulseHandPose _handPose;
	private SceneModel _posedViewModel;

	public PulseProjector()
	{
		UsesAmmo = false;
	}

	protected override void OnControl()
	{
		var player = Owner;
		if ( !player.IsValid() || !player.IsLocalPlayer || player.Health <= 0 )
			return;

		if ( !Input.MouseCursorVisible && Input.Pressed( "attack1" ) )
			BeginScan( player );

		AdvanceScan( player );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( !IsProxy || _scan?.HasStarted != true )
			return;

		var holder = Owner;
		if ( !IsActive || !holder.IsValid() || holder.Health <= 0 )
		{
			ClearScan();
			return;
		}

		var camera = Scene.Camera;
		var viewer = Player.FindLocalPlayer();
		if ( !camera.IsValid() || !viewer.IsValid() || viewer.Health <= 0
			|| !PulseScanSettings.ShouldShowSharedScans
			|| viewer.WorldPosition.DistanceSquared( holder.WorldPosition ) > SharedScanDistance * SharedScanDistance )
		{
			DetachCamera();
			return;
		}

		AdvanceScan( holder );
		DrawWorldProjection( holder, camera, holder.EyeTransform.Rotation );
	}

	private void AdvanceScan( Player player )
	{
		if ( _scan?.IsScanning == true )
		{
			var trace = Scene.Trace.IgnoreGameObjectHierarchy( player.GameObject )
				.IgnoreGameObjectHierarchy( GameObject );
			_scan.Advance( trace );
			if ( _timeSinceEntityRefresh >= EntityRefreshInterval || !_scan.IsScanning )
				DiscoverMarkers( player, trace );
		}
	}

	// Sandbox can also dispatch these from a wired contraption. The projector only scans while held.
	protected override void OnPrimaryDown() { }
	protected override void OnSecondaryDown() { }

	private void BeginScan( Player player )
	{
		var origin = player.EyeTransform.Position;
		var range = PulseScanSettings.GetDistance( ScanRange );
		var spacing = Math.Clamp( float.IsFinite( ProbeSpacing ) ? ProbeSpacing : 64f, MinProbeSpacing, MaxProbeSpacing );
		MapOrbit = Rotation.Identity;
		MapPan = Vector2.Zero;
		StartScan( origin, range, spacing );

		if ( Network.Active && Network.IsOwner )
			ShareScan( origin, range, spacing );
	}

	[Rpc.Broadcast( NetFlags.OwnerOnly )]
	private void ShareScan( Vector3 origin, float range, float spacing )
	{
		var holder = Owner;
		if ( !IsProxy || !IsActive || !holder.IsValid() || holder.Health <= 0
			|| !float.IsFinite( origin.x ) || !float.IsFinite( origin.y ) || !float.IsFinite( origin.z )
			|| !float.IsFinite( range ) || !float.IsFinite( spacing ) )
			return;

		StartScan( origin, Math.Clamp( range, PulseScanSettings.MinDistance, PulseScanSettings.MaxDistance ),
			Math.Clamp( spacing, MinProbeSpacing, MaxProbeSpacing ) );
	}

	private void StartScan( Vector3 origin, float range, float spacing )
	{
		_scan ??= new ReachableAreaScan();
		_scan.Start( origin, range, spacing );
		_entities.Clear();
		_timeSinceEntityRefresh = EntityRefreshInterval;
	}

	public override void OnCameraMove( Player player, ref Angles angles )
	{
		base.OnCameraMove( player, ref angles );
		if ( _scan?.HasStarted != true || !player.IsLocalPlayer || Input.MouseCursorVisible )
			return;

		var pan = Input.Keyboard.Down( "mouse3" );
		if ( !pan && !Input.Down( "attack2" ) )
			return;

		var mouse = Input.MouseDelta;
		if ( pan )
		{
			MapPan = new Vector2( Math.Clamp( MapPan.x + mouse.x * 0.025f, -8f, 8f ),
				Math.Clamp( MapPan.y - mouse.y * 0.025f, -5f, 5f ) );
		}
		else
		{
			MapOrbit = Rotation.FromYaw( -mouse.x * 0.3f ) * Rotation.FromPitch( mouse.y * 0.3f ) * MapOrbit;
		}

		angles = default;
	}

	protected override void CreateViewModel()
	{
		base.CreateViewModel();

		var renderer = ViewModel?.GetComponent<BaseWeaponModel>()?.Renderer;
		if ( !renderer.IsValid() )
			return;

		// Use Sandbox's installed hand model without declaring it as an add-on asset dependency.
		renderer.Model = Model.Load( "weapons/shared/first_person/v_first_person_arms_human.vmdl" );
	}

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		base.PlaceViewModel( camera, view );
		var player = Owner;
		if ( !player.IsValid() || !player.IsLocalPlayer || player.Health <= 0 )
			return;

		if ( player.Controller.ThirdPerson )
		{
			DrawWorldProjection( player, camera, view.Rotation );
			return;
		}

		var renderer = ViewModel?.GetComponent<BaseWeaponModel>()?.Renderer;
		if ( !renderer.IsValid() || !renderer.Enabled || !renderer.SceneModel.IsValid()
			|| renderer.Model is not { IsError: false } model || !model.Bones.HasBone( PulseHandPose.HandBone ) )
		{
			_commands?.Reset();
			return;
		}

		if ( _posedViewModel != renderer.SceneModel )
		{
			_handPose = new PulseHandPose( renderer.Model );
			_handPose.Apply( renderer.SceneModel );
			_posedViewModel = renderer.SceneModel;
		}

		DrawProjection( player, camera, view.Rotation, renderer.WorldTransform.ToWorld( _handPose.Palm ), Stage.AfterViewmodel );
	}

	private void DrawWorldProjection( Player holder, CameraComponent camera, Rotation view )
	{
		var body = HolderRenderer;
		if ( body.IsValid() && body.TryGetBoneTransform( PulseHandPose.HandBone, out var wrist ) )
			DrawProjection( holder, camera, view, wrist.ToWorld( PulseHandPose.GetPalmOffset( body.Model ) ), Stage.AfterTransparent );
		else
			DetachCamera();
	}

	protected override void UpdateBodyAnimations( SkinnedModelRenderer body )
	{
		base.UpdateBodyAnimations( body );
		var player = Owner;
		if ( !player.IsValid() || player.Health <= 0 || player.IsSeated )
			return;

		var eye = player.EyeTransform;
		var facing = Rotation.FromYaw( eye.Rotation.Yaw() );
		var wrist = new Transform( eye.Position + facing * new Vector3( 18f, -10f, -13f ),
			facing * Rotation.FromYaw( 15f ) * PulseHandPose.GetPalmOffset( body.Model ).Rotation.Inverse );
		body.Animation.Parameters.TrySet( $"ik.{RightHandIk}", body.WorldTransform.ToLocal( wrist ) );
		body.Animation.Parameters.TrySet( $"ik.{RightHandIk}.enabled", true );
	}

	private void DrawProjection( Player player, CameraComponent camera, Rotation view, Transform palm, Stage stage )
	{
		if ( _scan?.HasStarted != true )
			return;

		_commands ??= new CommandList( "Pulse Projector" );
		_instances ??= new Transform[DrawBatchSize];
		if ( _camera != camera || _projectionStage != stage )
		{
			DetachCamera();
			_camera = camera;
			_projectionStage = stage;
			_camera.AddCommandList( _commands, stage );
		}

		_commands.Reset();
		var center = palm.Position + palm.Rotation.Up * 7f + view.Right * MapPan.x + view.Up * MapPan.y;
		var heading = Rotation.FromYaw( -player.EyeTransform.Rotation.Yaw() );
		var mapRotation = view * Rotation.FromPitch( -35f ) * MapOrbit * heading;
		var points = _scan.Points;
		var colors = stage == Stage.AfterViewmodel
			? GetProjectionColors( ref _overlayColors, overlay: true )
			: GetProjectionColors( ref _worldColors, overlay: false );
		var scale = ProjectionRadius / _scan.Range;
		var visible = 0;
		for ( var i = 0; i < points.Count; i++ )
		{
			_instances[visible++] = new Transform(
				center + mapRotation * (points[i] * scale),
				mapRotation, Vector3.One * DotRadius );
			if ( visible == DrawBatchSize )
			{
				_commands.DrawModelInstanced( colors.Surface.Model, _instances.AsSpan( 0, visible ), colors.Surface.Attributes );
				visible = 0;
			}
		}

		if ( visible > 0 )
			_commands.DrawModelInstanced( colors.Surface.Model, _instances.AsSpan( 0, visible ), colors.Surface.Attributes );

		DrawMarkers( GetEntityMarkers(), center, mapRotation, scale, colors.Entity );
		DrawMarkers( GetActorMarkers( player ), center, mapRotation, scale, colors.Actor );
		_instances[0] = new Transform( center, mapRotation, Vector3.One * (MarkerRadius * 1.3f) );
		_commands.DrawModelInstanced( colors.Origin.Model, _instances.AsSpan( 0, 1 ), colors.Origin.Attributes );
	}

	private void DiscoverMarkers( Player player, SceneTrace trace )
	{
		_timeSinceEntityRefresh = 0;
		RefreshEntities();

		foreach ( var (target, position) in GetEntityMarkers() )
			_scan.Detect( trace, target, position );

		foreach ( var (target, position) in GetActorMarkers( player ) )
			_scan.Detect( trace, target, position );
	}

	private void RefreshEntities()
	{
		_entities.Clear();

		foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
			_entities.Add( body.GameObject.GetComponentInParent<Ownable>()?.GameObject ?? body.GameObject );

		foreach ( var prop in Scene.GetAllComponents<Prop>() )
			_entities.Add( prop.GameObject.GetComponentInParent<Ownable>()?.GameObject ?? prop.GameObject );

		foreach ( var owned in Scene.GetAllComponents<Ownable>() )
			_entities.Add( owned.GameObject );

		foreach ( var go in Scene.GetAllObjects( false ) )
		{
			if ( go.Tags.Has( "entity" ) || go.Tags.Has( "removable" ) )
				_entities.Add( go );
		}

		_entities.RemoveWhere( go => go.GetComponentInParent<Player>() is not null
			|| go.GetComponentInParent<BaseNpc>() is not null
			|| go.GetComponentInChildren<Player>() is not null
			|| go.GetComponentInChildren<BaseNpc>() is not null );
	}

	private IEnumerable<(GameObject Target, Vector3 Position)> GetEntityMarkers()
	{
		foreach ( var entity in _entities )
		{
			if ( entity.IsValid() && entity.Active )
				yield return (entity, entity.WorldPosition);
		}
	}

	private IEnumerable<(GameObject Target, Vector3 Position)> GetActorMarkers( Player owner )
	{
		foreach ( var player in Scene.GetAllComponents<Player>() )
		{
			if ( player != owner && player.Health > 0 )
				yield return (player.GameObject, player.EyeTransform.Position);
		}

		foreach ( var npc in Scene.GetAllComponents<BaseNpc>() )
		{
			if ( npc.Health > 0 )
				yield return (npc.GameObject, npc.EyePosition);
		}
	}

	private void DrawMarkers( IEnumerable<(GameObject Target, Vector3 Position)> markers, Vector3 center, Rotation rotation, float scale, ProjectionDots dots )
	{
		var count = 0;
		var rangeSquared = _scan.Range * _scan.Range;
		foreach ( var (target, position) in markers )
		{
			var offset = position - _scan.Origin;
			if ( !_scan.HasDetected( target ) || offset.LengthSquared > rangeSquared )
				continue;

			_instances[count++] = new Transform( center + rotation * (offset * scale), rotation, Vector3.One * MarkerRadius );
			if ( count == DrawBatchSize )
			{
				_commands.DrawModelInstanced( dots.Model, _instances.AsSpan( 0, count ), dots.Attributes );
				count = 0;
			}
		}

		if ( count > 0 )
			_commands.DrawModelInstanced( dots.Model, _instances.AsSpan( 0, count ), dots.Attributes );
	}

	private static ProjectionColors GetProjectionColors( ref ProjectionColors cached, bool overlay )
	{
		var palette = PulseScanSettings.Colors;
		if ( cached?.Palette == palette )
			return cached;

		// Editor-local clients may receive the addon's code without its compiled shader.
		if ( !FileSystem.Mounted.FileExists( ProjectionShader + "_c" ) )
			return cached = new ProjectionColors( palette,
				CreateFallbackDots( palette.Surface ),
				CreateFallbackDots( palette.Origin ),
				CreateFallbackDots( palette.Actor ),
				CreateFallbackDots( palette.Entity ) );

		_dotModel ??= CreateDotModel( Material.Create( "pulse_projection", ProjectionShader ) );
		return cached = new ProjectionColors( palette,
			CreateTintedDots( _dotModel, palette.Surface, 2.5f, overlay ),
			CreateTintedDots( _dotModel, palette.Origin, 1.8f, overlay ),
			CreateTintedDots( _dotModel, palette.Actor, 1.4f, overlay ),
			CreateTintedDots( _dotModel, palette.Entity, 1.4f, overlay ) );
	}

	private static ProjectionDots CreateFallbackDots( Color color ) =>
		new( CreateDotModel( Material.Load( "materials/tools/vertex_color_solid.vmat" ), color.ToColor32( srgb: false ) ), null );

	private static ProjectionDots CreateTintedDots( Model model, Color color, float intensity, bool overlay )
	{
		var attributes = new RenderAttributes();
		attributes.Set( "PulseColor", new Vector4( ToLinear( color.r ) * intensity,
			ToLinear( color.g ) * intensity, ToLinear( color.b ) * intensity, 1f ) );
		attributes.SetCombo( "D_NO_ZTEST", overlay ? 1 : 0 );
		return new ProjectionDots( model, attributes );
	}

	private static float ToLinear( float channel ) =>
		channel <= 0.04045f ? channel / 12.92f : MathF.Pow( (channel + 0.055f) / 1.055f, 2.4f );

	private readonly record struct ProjectionDots( Model Model, RenderAttributes Attributes );
	private sealed record ProjectionColors( PulseScanSettings.Palette Palette, ProjectionDots Surface,
		ProjectionDots Origin, ProjectionDots Actor, ProjectionDots Entity );

	private static Model CreateDotModel( Material material, Color32? vertexColor = null )
	{
		var vertices = new Vertex[]
		{
			new( Vector3.Up ), new( Vector3.Down ),
			new( Vector3.Forward ), new( Vector3.Left ),
			new( Vector3.Backward ), new( Vector3.Right )
		};
		if ( vertexColor is { } color )
		{
			for ( var i = 0; i < vertices.Length; i++ )
				vertices[i].Color = color;
		}
		int[] indices =
		[
			0, 2, 3, 0, 3, 4, 0, 4, 5, 0, 5, 2,
			1, 3, 2, 1, 4, 3, 1, 5, 4, 1, 2, 5
		];
		var mesh = new Mesh( material )
		{
			Bounds = new BBox( -Vector3.One, Vector3.One )
		};
		mesh.CreateVertexBuffer<Vertex>( vertices.Length, vertices.AsSpan() );
		mesh.CreateIndexBuffer( indices.Length, indices.AsSpan() );
		return Model.Builder.AddMesh( mesh ).Create();
	}

	protected override void OnHolstered()
	{
		ClearHandIk();
		ClearScan();
		base.OnHolstered();
	}

	public override void OnPlayerDeath( PlayerDiedParams args )
	{
		ClearHandIk();
		ClearScan();
		base.OnPlayerDeath( args );
	}

	protected override void OnDisabled()
	{
		ClearHandIk();
		ClearScan();
		base.OnDisabled();
	}

	protected override void OnDestroy()
	{
		ClearHandIk();
		ClearScan();
		base.OnDestroy();
	}

	private void ClearScan()
	{
		_handPose = null;
		_posedViewModel = null;
		_scan?.Clear();
		_entities.Clear();
		_commands?.Reset();
		DetachCamera();
	}

	private void ClearHandIk()
	{
		if ( HolderRenderer is { } body && body.IsValid() )
			body.Animation.Parameters.TrySet( $"ik.{RightHandIk}.enabled", false );
	}

	private void DetachCamera()
	{
		if ( _camera.IsValid() )
			_camera.RemoveCommandList( _commands );

		_camera = null;
	}
}
