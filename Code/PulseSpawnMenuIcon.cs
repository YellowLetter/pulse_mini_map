using Sandbox;
using Sandbox.UI;

namespace PulseMiniMap;

internal sealed class PulseSpawnMenuIcon : GameObjectSystem<PulseSpawnMenuIcon>
{
	private const string ProjectorIdent = "entity:entity/pulse_projector.sent";
	private const string IconPath = "entity/pulse_projector.sent.t.png";

	public PulseSpawnMenuIcon( Scene scene ) : base( scene )
	{
		Listen( Stage.StartUpdate, 0, Update, nameof( PulseSpawnMenuIcon ) );
	}

	private void Update()
	{
		if ( Scene != Game.ActiveScene || !SpawnMenuHost.IsOpen )
			return;

		if ( SpawnMenuHost.GetActiveMode() is SpawnMenu menu )
			ApplyIcon( menu );
	}

	private static void ApplyIcon( Panel panel )
	{
		if ( panel is SpawnMenuIcon tile )
		{
			if ( tile.Ident == ProjectorIdent && tile.Icon != IconPath )
				tile.Icon = IconPath;

			return;
		}

		foreach ( var child in panel.Children )
			ApplyIcon( child );
	}
}
