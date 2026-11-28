using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.UI;

public static class PulsePreferences
{
	private const string Path = "pulse-mini-map-settings.json";
	private static readonly Dictionary<string, float> Values = new Dictionary<string, float>();

	private static void Load()
	{
		if ( Values.Count != 0 )
			return;

		Values["loaded"] = 1f;
		if ( !FileSystem.Data.FileExists( Path ) )
			return;

		var saved = FileSystem.Data.ReadJson<Dictionary<string, float>>( Path );
		if ( saved is not null )
		{
			foreach ( var pair in saved )
				Values[pair.Key] = pair.Value;
		}
	}

	public static float Read( string key, float fallback )
	{
		Load();
		if ( !Values.ContainsKey( key ) )
			return fallback;

		float value = Values[key];
		return float.IsFinite( value ) ? value : fallback;
	}

	public static void Write( string key, float value )
	{
		Load();
		Values[key] = value;
		FileSystem.Data.WriteJson( Path, Values );
	}

	public static Color ReadColor( string key, Color fallback )
	{
		return new Color( Read( key + ".r", fallback.r ), Read( key + ".g", fallback.g ), Read( key + ".b", fallback.b ) );
	}

	public static void WriteColor( string key, Color color )
	{
		Load();
		Values[key + ".r"] = color.r;
		Values[key + ".g"] = color.g;
		Values[key + ".b"] = color.b;
		FileSystem.Data.WriteJson( Path, Values );
	}

	public static float GetDistance( float fallback ) => Math.Clamp( Read( "distance", fallback ), 128f, 1536f );
	public static bool ShowShared() => Read( "shared", 1f ) != 0f;
	public static Color SurfaceColor() => ReadColor( "surface", Color.White );
	public static Color OriginColor() => ReadColor( "origin", new Color( 0f, 0.218f, 1f ) );
	public static Color ActorColor() => ReadColor( "actor", Color.Red );
	public static Color EntityColor() => ReadColor( "entity", new Color( 1f, 0.862f, 0f ) );
}

public sealed class PulseWorkshopPreferences
{
	[Property, Title( "Scan Distance" ), Range( 128f, 1536f ), Step( 32f )]
	public float ScanDistance
	{
		get => PulsePreferences.GetDistance( 1024f );
		set => PulsePreferences.Write( "distance", Math.Clamp( value, 128f, 1536f ) );
	}

	[Property, Title( "Show Other Players’ Scans" ), Order( 10 )]
	public bool ShowOtherPlayersScans
	{
		get => PulsePreferences.ShowShared();
		set => PulsePreferences.Write( "shared", value ? 1f : 0f );
	}

	[Property, Title( "Scanned Surfaces" ), Group( "Colours" ), Order( 20 )]
	public Color SurfaceColor
	{
		get => PulsePreferences.SurfaceColor();
		set => PulsePreferences.WriteColor( "surface", value );
	}

	[Property, Title( "Scan Origin" ), Group( "Colours" ), Order( 21 )]
	public Color OriginColor
	{
		get => PulsePreferences.OriginColor();
		set => PulsePreferences.WriteColor( "origin", value );
	}

	[Property, Title( "Players and NPCs" ), Group( "Colours" ), Order( 22 )]
	public Color ActorColor
	{
		get => PulsePreferences.ActorColor();
		set => PulsePreferences.WriteColor( "actor", value );
	}

	[Property, Title( "Other Entities" ), Group( "Colours" ), Order( 23 )]
	public Color EntityColor
	{
		get => PulsePreferences.EntityColor();
		set => PulsePreferences.WriteColor( "entity", value );
	}
}

[Icon( "radar" )]
[Title( "Pulse Mini-Map" )]
[Group( "#spawnmenu.utility.group.utilities" )]
[Order( 4 )]
public sealed class PulseWorkshopSettingsPage : UtilityPage
{
	public PulseWorkshopSettingsPage()
	{
		var sheet = new UISheet();
		sheet.Target = new PulseWorkshopPreferences();
		sheet.Parent = this;
	}
}
