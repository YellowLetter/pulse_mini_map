using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.Npcs;
using Sandbox.Rendering;

[Title( "Pulse Projector" )]
public sealed class PulseWorkshopProjector : BaseSandboxWeapon
{
	private const float ProjectionRadius = 9f;
	private const float DotRadius = 0.07f;
	private const float MarkerRadius = 0.25f;
	private const float EntityRefreshInterval = 0.25f;
	private const float SharedScanDistance = 384f;
	private const string RightHandIk = "hand_right";
	private const float MinProbeSpacing = 32f;
	private const float MaxProbeSpacing = 96f;

	[Property, Group( "Scan" ), Range( 128f, 1536f )]
	[Description( "Default scan radius in world units until the player sets a distance in the spawn menu." )]
	public float ScanRange { get; set; } = 1024f;

	[Property, Group( "Scan" ), Range( 32f, 96f )]
	[Description( "Distance between probes. Smaller values can find tighter openings and take longer to scan." )]
	public float ProbeSpacing { get; set; } = 64f;

	private PulseReachableAreaScan _scan;
	[Sync] private Rotation MapOrbit { get; set; } = Rotation.Identity;
	[Sync] private Vector2 MapPan { get; set; }
	private CameraComponent _camera;
	private CommandList _commands;
	private Stage _projectionStage;
	private Model _dotModel;
	private Material _dotMaterial;
	private PlayerController _lookController;
	private bool _previousLookControls;
	private readonly PulseDotBatch _surface = new PulseDotBatch( true );
	private readonly PulseDotBatch _origin = new PulseDotBatch();
	private readonly PulseDotBatch _actors = new PulseDotBatch();
	private readonly PulseDotBatch _props = new PulseDotBatch();
	private readonly HashSet<GameObject> _entities = new();
	private RealTimeSince _timeSinceEntityRefresh;
	private PulseWorkshopHandPose _handPose;
	private SceneModel _posedViewModel;

	private Player WeaponPlayer => GetComponentInParent<Player>( true );

	public PulseWorkshopProjector()
	{
		UsesAmmo = false;
	}

	protected override void OnControl()
	{
		var player = WeaponPlayer;
		if ( !player.IsValid() || !player.IsLocalPlayer || player.Health <= 0 )
			return;

		if ( !Input.MouseCursorVisible && Input.Pressed( "attack1" ) )
			BeginScan( player );

		AdvanceScan( player );
		UpdateMapInput( player );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		if ( !IsProxy || _scan is null || !_scan.HasStarted )
			return;

		var holder = WeaponPlayer;
		if ( !IsActive || !holder.IsValid() || holder.Health <= 0 )
		{
			ClearScan();
			return;
		}

		var camera = Scene.Camera;
		var viewer = Player.FindLocalPlayer();
		if ( !camera.IsValid() || !viewer.IsValid() || viewer.Health <= 0
			|| !PulsePreferences.ShowShared()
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
		if ( _scan is not null && _scan.IsScanning )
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
		var range = PulsePreferences.GetDistance( ScanRange );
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
		var holder = WeaponPlayer;
		if ( !IsProxy || !IsActive || !holder.IsValid() || holder.Health <= 0
			|| !float.IsFinite( origin.x ) || !float.IsFinite( origin.y ) || !float.IsFinite( origin.z )
			|| !float.IsFinite( range ) || !float.IsFinite( spacing ) )
			return;

		StartScan( origin, Math.Clamp( range, 128f, 1536f ),
			Math.Clamp( spacing, MinProbeSpacing, MaxProbeSpacing ) );
	}

	private void StartScan( Vector3 origin, float range, float spacing )
	{
		_scan ??= new PulseReachableAreaScan();
		_scan.Start( origin, range, spacing );
		_entities.Clear();
		_surface.Clear();
		_timeSinceEntityRefresh = EntityRefreshInterval;
	}

	private void UpdateMapInput( Player player )
	{
		var controller = player.Controller;
		bool active = _scan is not null && _scan.HasStarted && controller.IsValid() && !Input.MouseCursorVisible;
		bool pan = active && Input.Keyboard.Down( "mouse3" );
		if ( !active || (!pan && !Input.Down( "attack2" )) )
		{
			RestoreLookControls();
			return;
		}

		if ( !_lookController.IsValid() || _lookController != controller )
		{
			RestoreLookControls();
			_lookController = controller;
			_previousLookControls = controller.UseLookControls;
			controller.UseLookControls = false;
		}

		var mouse = Input.MouseDelta;
		if ( pan )
			MapPan = new Vector2( Math.Clamp( MapPan.x + mouse.x * 0.025f, -8f, 8f ),
				Math.Clamp( MapPan.y - mouse.y * 0.025f, -5f, 5f ) );
		else
			MapOrbit = Rotation.FromYaw( -mouse.x * 0.3f ) * Rotation.FromPitch( mouse.y * 0.3f ) * MapOrbit;
	}

	private void RestoreLookControls()
	{
		if ( _lookController.IsValid() )
			_lookController.UseLookControls = _previousLookControls;
		_lookController = null;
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

	protected override void OnPreRender()
	{
		var player = WeaponPlayer;
		var camera = Scene.Camera;
		if ( !IsActive || !player.IsValid() || !player.IsLocalPlayer || player.Health <= 0 || !camera.IsValid() )
			return;

		var rotation = camera.WorldRotation;
		if ( player.Controller.ThirdPerson )
		{
			DrawWorldProjection( player, camera, rotation );
			return;
		}

		var renderer = ViewModel?.GetComponent<BaseWeaponModel>()?.Renderer;
		if ( !renderer.IsValid() || !renderer.Enabled || !renderer.SceneModel.IsValid()
			|| renderer.Model is not { IsError: false } model || !model.Bones.HasBone( "hand_R" ) )
		{
			_commands?.Reset();
			return;
		}

		if ( !_posedViewModel.IsValid() || _posedViewModel != renderer.SceneModel )
		{
			_handPose = new PulseWorkshopHandPose( renderer.Model );
			_handPose.Apply( renderer.SceneModel );
			_posedViewModel = renderer.SceneModel;
		}

		DrawProjection( player, camera, rotation, renderer.WorldTransform.ToWorld( _handPose.Palm ), Stage.AfterViewmodel );
	}

	private void DrawWorldProjection( Player holder, CameraComponent camera, Rotation view )
	{
		var body = HolderRenderer;
		if ( body.IsValid() && body.SceneModel.IsValid() && body.Model.IsValid() && body.Model.Bones.HasBone( "hand_R" ) )
		{
			var wrist = body.SceneModel.GetBoneWorldTransform( body.Model.Bones.GetBone( "hand_R" ).Index );
			DrawProjection( holder, camera, view, wrist.ToWorld( PulseWorkshopHandPose.GetPalmOffset( body.Model ) ), Stage.AfterTransparent );
		}
		else
			DetachCamera();
	}

	protected override void UpdateBodyAnimations( SkinnedModelRenderer body )
	{
		base.UpdateBodyAnimations( body );
		var player = WeaponPlayer;
		if ( !player.IsValid() || player.Health <= 0 || player.IsSeated )
			return;

		var eye = player.EyeTransform;
		var facing = Rotation.FromYaw( eye.Rotation.Yaw() );
		var wrist = new Transform( eye.Position + facing * new Vector3( 18f, -10f, -13f ),
			facing * Rotation.FromYaw( 15f ) * PulseWorkshopHandPose.GetPalmOffset( body.Model ).Rotation.Inverse );
		body.Animation.Parameters.TrySet( $"ik.{RightHandIk}", body.WorldTransform.ToLocal( wrist ) );
		body.Animation.Parameters.TrySet( $"ik.{RightHandIk}.enabled", true );
	}

	private void DrawProjection( Player player, CameraComponent camera, Rotation view, Transform palm, Stage stage )
	{
		if ( _scan is null || !_scan.HasStarted )
			return;

		_commands ??= new CommandList( "Pulse Projector" );
		_dotMaterial ??= Material.Create( "pulse_projection", "shaders/pulse_projection.shader" );
		_dotModel ??= CreateDotModel( _dotMaterial );
		if ( !_camera.IsValid() || _camera != camera || _projectionStage != stage )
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
		var scale = ProjectionRadius / _scan.Range;
		bool overlay = stage == Stage.AfterViewmodel;
		var points = _scan.Points;
		for ( int i = _surface.Count; i < points.Count; i++ )
			_surface.Add( points[i], DotRadius );

		_props.Clear();
		_actors.Clear();
		_origin.Clear();
		_origin.Add( Vector3.Zero, MarkerRadius * 1.3f );
		foreach ( var marker in GetEntityMarkers() )
			AddMarker( _props, marker );
		foreach ( var marker in GetActorMarkers( player ) )
			AddMarker( _actors, marker );

		_surface.Draw( _commands, _dotModel, _dotMaterial, center, mapRotation, scale, PulsePreferences.SurfaceColor(), 2.5f, overlay );
		_props.Draw( _commands, _dotModel, _dotMaterial, center, mapRotation, scale, PulsePreferences.EntityColor(), 1.4f, overlay );
		_actors.Draw( _commands, _dotModel, _dotMaterial, center, mapRotation, scale, PulsePreferences.ActorColor(), 1.4f, overlay );
		_origin.Draw( _commands, _dotModel, _dotMaterial, center, mapRotation, scale, PulsePreferences.OriginColor(), 1.8f, overlay );
	}

	private void DiscoverMarkers( Player player, SceneTrace trace )
	{
		_timeSinceEntityRefresh = 0;
		RefreshEntities();

		foreach ( var marker in GetEntityMarkers() )
			_scan.Detect( trace, marker.Target, marker.Position );

		foreach ( var marker in GetActorMarkers( player ) )
			_scan.Detect( trace, marker.Target, marker.Position );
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

	private List<PulseProjectionMarker> GetEntityMarkers()
	{
		var markers = new List<PulseProjectionMarker>();
		foreach ( var entity in _entities )
		{
			if ( entity.IsValid() && entity.Active )
				markers.Add( new PulseProjectionMarker( entity, entity.WorldPosition ) );
		}
		return markers;
	}

	private List<PulseProjectionMarker> GetActorMarkers( Player owner )
	{
		var markers = new List<PulseProjectionMarker>();
		foreach ( var player in Scene.GetAllComponents<Player>() )
		{
			if ( player != owner && player.Health > 0 )
				markers.Add( new PulseProjectionMarker( player.GameObject, player.EyeTransform.Position ) );
		}
		foreach ( var npc in Scene.GetAllComponents<BaseNpc>() )
		{
			if ( npc.Health > 0 )
				markers.Add( new PulseProjectionMarker( npc.GameObject, npc.EyePosition ) );
		}
		return markers;
	}

	private void AddMarker( PulseDotBatch batch, PulseProjectionMarker marker )
	{
		var offset = marker.Position - _scan.Origin;
		if ( _scan.HasDetected( marker.Target ) && offset.LengthSquared <= _scan.Range * _scan.Range )
			batch.Add( offset, MarkerRadius );
	}

	private Model CreateDotModel( Material material )
	{
		var vertices = new List<Vertex>();
		vertices.Add( new Vertex( Vector3.Up ) );
		vertices.Add( new Vertex( Vector3.Down ) );
		vertices.Add( new Vertex( Vector3.Forward ) );
		vertices.Add( new Vertex( Vector3.Left ) );
		vertices.Add( new Vertex( Vector3.Backward ) );
		vertices.Add( new Vertex( Vector3.Right ) );
		var indices = new List<int> { 0, 2, 3, 0, 3, 4, 0, 4, 5, 0, 5, 2, 1, 3, 2, 1, 4, 3, 1, 5, 4, 1, 2, 5 };
		var mesh = new Mesh( material ) { Bounds = new BBox( -Vector3.One, Vector3.One ) };
		mesh.CreateVertexBuffer<Vertex>( vertices.Count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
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
		RestoreLookControls();
		_surface.Clear();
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
