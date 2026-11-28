using Sandbox;

internal sealed class PulseWorkshopHandPose
{
	public const string HandBone = "hand_R";

	private readonly Transform[] _bones;
	public Transform Palm { get; private set; }

	public PulseWorkshopHandPose( Model model )
	{
		var shoulder = model.Bones.GetBone( "arm_upper_R" );
		var elbow = model.Bones.GetBone( "arm_lower_R" );
		var wrist = model.Bones.GetBone( HandBone );
		var otherShoulder = model.Bones.GetBone( "arm_upper_L" );

		var bindShoulder = model.GetBoneTransform( shoulder.Index );
		var bindElbow = model.GetBoneTransform( elbow.Index );
		var bindWrist = model.GetBoneTransform( wrist.Index );
		var palmOffset = GetPalmOffset( model );
		var bindPalm = bindWrist.ToWorld( palmOffset );

		var upperArm = bindElbow.Position - bindShoulder.Position;
		var forearm = bindWrist.Position - bindElbow.Position;
		var upperDirection = new Vector3( 0.86f, -0.24f, -0.45f ).Normal;
		var lowerDirection = new Vector3( 0.87f, 0.38f, 0.31f ).Normal;
		var shoulderPosition = new Vector3( 4f, -9f, -9f );
		var elbowPosition = shoulderPosition + upperDirection * upperArm.Length;
		var wristPosition = elbowPosition + lowerDirection * forearm.Length;

		var upperRotation = Rotation.FromToRotation( upperArm.Normal, upperDirection );
		var lowerRotation = Rotation.LookAt( lowerDirection, Vector3.Up )
			* Rotation.LookAt( forearm, bindPalm.Rotation.Up ).Inverse;
		var palmRotation = Rotation.LookAt( new Vector3( 1f, 0.35f, 0.1f ), Vector3.Up );
		var posedShoulder = new Transform( shoulderPosition, upperRotation * bindShoulder.Rotation );
		var posedElbow = new Transform( elbowPosition, lowerRotation * bindElbow.Rotation );
		var posedWrist = new Transform( wristPosition, palmRotation * palmOffset.Rotation.Inverse );
		Palm = posedWrist.ToWorld( palmOffset );

		_bones = new Transform[model.BoneCount];
		foreach ( var bone in model.Bones.AllBones )
		{
			var pose = model.GetBoneTransform( bone.Index );
			for ( var ancestor = bone; ancestor is not null; ancestor = ancestor.Parent )
			{
				if ( ancestor == wrist )
					pose = posedWrist.ToWorld( bindWrist.ToLocal( pose ) );
				else if ( ancestor == elbow )
					pose = posedElbow.ToWorld( bindElbow.ToLocal( pose ) );
				else if ( ancestor == shoulder )
					pose = posedShoulder.ToWorld( bindShoulder.ToLocal( pose ) );
				else if ( ancestor == otherShoulder )
					pose.Position += Vector3.Backward * 80f;
				else
					continue;

				break;
			}

			_bones[bone.Index] = pose;
		}
	}

	public static Transform GetPalmOffset( Model model )
	{
		var wrist = model.GetBoneTransform( HandBone );
		if ( !model.Bones.HasBone( "finger_middle_0_R" ) || !model.Bones.HasBone( "finger_index_0_R" )
			|| !model.Bones.HasBone( "finger_pinky_0_R" ) )
			return new Transform( Vector3.Forward * 2f, Rotation.Identity );

		var middle = model.GetBoneTransform( "finger_middle_0_R" ).Position;
		var index = model.GetBoneTransform( "finger_index_0_R" ).Position;
		var pinky = model.GetBoneTransform( "finger_pinky_0_R" ).Position;
		var fingers = middle - wrist.Position;
		var normal = Vector3.Cross( index - pinky, fingers ).Normal;
		var palm = new Transform( wrist.Position + fingers * 0.6f, Rotation.LookAt( fingers, normal ) );
		return wrist.ToLocal( palm );
	}

	public void Apply( SceneModel sceneModel )
	{
		for ( var i = 0; i < _bones.Length; i++ )
			sceneModel.SetBoneOverride( i, _bones[i] );
	}
}
