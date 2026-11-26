using System;
using Sandbox;

namespace PulseMiniMap;

internal sealed class PulseScanSettings
{
	internal const float MinDistance = 128f;
	internal const float MaxDistance = 1536f;
	internal const float DefaultDistance = 1024f;
	private const string DistanceCookie = "pulse_mini_map.scan_distance";
	private const string SharedScansCookie = "pulse_mini_map.show_other_players_scans";
	private const string ColorsCookie = "pulse_mini_map.colors";

	private static readonly Palette DefaultColors = new(
		Color.White, new Color( 0f, 0.218f, 1f ), Color.Red, new Color( 1f, 0.862f, 0f ) );
	private static Palette _colors;

	[Property, Title( "Scan Distance" ), Range( MinDistance, MaxDistance ), Step( 32f )]
	[Description( "Radius of the next scan in world units. The hologram stays the same size." )]
	public float ScanDistance
	{
		get => GetDistance( DefaultDistance );
		set => Game.Cookies.Set( DistanceCookie, ClampDistance( value ) );
	}

	[Property, Title( "Show Other Players’ Scans" ), Order( 10 )]
	[Description( "See holograms above the hands of nearby players when they scan." )]
	public bool ShowOtherPlayersScans
	{
		get => ShouldShowSharedScans;
		set => Game.Cookies.Set( SharedScansCookie, value );
	}

	[Property, Title( "Scanned Surfaces" ), Group( "Colours" ), Order( 20 ), ColorUsage( false, false )]
	public Color SurfaceColor
	{
		get => Colors.Surface;
		set => SaveColors( Colors with { Surface = value.WithAlpha( 1f ) } );
	}

	[Property, Title( "Scan Origin" ), Group( "Colours" ), Order( 21 ), ColorUsage( false, false )]
	public Color OriginColor
	{
		get => Colors.Origin;
		set => SaveColors( Colors with { Origin = value.WithAlpha( 1f ) } );
	}

	[Property, Title( "Players and NPCs" ), Group( "Colours" ), Order( 22 ), ColorUsage( false, false )]
	public Color ActorColor
	{
		get => Colors.Actor;
		set => SaveColors( Colors with { Actor = value.WithAlpha( 1f ) } );
	}

	[Property, Title( "Other Entities" ), Group( "Colours" ), Order( 23 ), ColorUsage( false, false )]
	public Color EntityColor
	{
		get => Colors.Entity;
		set => SaveColors( Colors with { Entity = value.WithAlpha( 1f ) } );
	}

	internal static bool ShouldShowSharedScans => Game.Cookies.Get( SharedScansCookie, true );

	internal static Palette Colors => _colors ??= Game.Cookies.Get( ColorsCookie, DefaultColors ) ?? DefaultColors;

	internal static float GetDistance( float fallback ) =>
		ClampDistance( Game.Cookies.Get( DistanceCookie, fallback ) );

	private static void SaveColors( Palette colors )
	{
		Game.Cookies.Set( ColorsCookie, colors );
		_colors = colors;
	}

	private static float ClampDistance( float value ) =>
		Math.Clamp( float.IsFinite( value ) ? value : DefaultDistance, MinDistance, MaxDistance );

	internal sealed record Palette( Color Surface, Color Origin, Color Actor, Color Entity );
}
