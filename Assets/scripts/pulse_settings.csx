using System;
using System.Collections.Generic;
using Sandbox;
using Sandbox.UI;

public static class PulsePreferences
{
	private const string Path = "pulse-mini-map-settings.json";
	// Breen requires static fields in static classes to be readonly.
	private static readonly Dictionary<string, float>[] SavedValues = new Dictionary<string, float>[1];

	private static Dictionary<string, float> Load()
	{
		var values = SavedValues[0];
		if ( values is not null )
			return values;

		if ( FileSystem.Data.FileExists( Path ) )
			values = FileSystem.Data.ReadJson<Dictionary<string, float>>( Path );

		values ??= new Dictionary<string, float>();
		SavedValues[0] = values;
		return values;
	}

	public static float Read( string key, float fallback )
	{
		var values = Load();
		if ( !values.ContainsKey( key ) )
			return fallback;

		float value = values[key];
		return float.IsFinite( value ) ? value : fallback;
	}

	public static void Write( string key, float value )
	{
		var values = Load();
		values[key] = value;
		FileSystem.Data.WriteJson( Path, values );
	}

	public static Color ReadColor( string key, Color fallback )
	{
		return new Color( Read( key + ".r", fallback.r ), Read( key + ".g", fallback.g ), Read( key + ".b", fallback.b ) );
	}

	public static void WriteColor( string key, Color color )
	{
		var values = Load();
		values[key + ".r"] = color.r;
		values[key + ".g"] = color.g;
		values[key + ".b"] = color.b;
		FileSystem.Data.WriteJson( Path, values );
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
