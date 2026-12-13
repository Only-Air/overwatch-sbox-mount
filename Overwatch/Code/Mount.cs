using System;
using System.Threading.Tasks;

namespace Overwatch;

/// <summary>
/// Overwatch content mount.
///
/// The s&amp;box editor does not let a mount read the game folder: <c>System.IO</c> is a prohibited API in
/// shipped code, and <c>InitializeContext</c> only exposes Steam file systems, so the NetEase (CN)
/// client at <c>C:\Program Files (x86)\Overwatch</c> is out of reach from inside the engine.
///
/// So this mount mounts a *local content pack* instead: run the tools in this repository against your
/// own install, drop the output into the s&amp;box data folder under <c>overwatch/</c>, and the mount
/// turns it into models at runtime (geometry, skin weights and cloth are all built by the code shipped
/// with this package). Nothing is redistributed and nothing touches the running game.
/// </summary>
public class OverwatchMount : BaseGameMount
{
	public override string Ident => "overwatch";
	public override string Title => "Overwatch";

	/// <summary>Overwatch 2 on Steam, so a Steam install can be picked up if one exists.</summary>
	public override long? SteamAppId => 2357570;

	/// <summary>True when the converted content pack is present in the data folder.</summary>
	public static bool ContentReady => OwMountContent.Exists( "reaper_body.obj" );

	protected override void Initialize( InitializeContext context )
	{
		IsInstalled = ContentReady;

		// Where does this process actually look for data? Printed so the content pack can be dropped in
		// the right place instead of guessing.
		var dataRoot = "(null)";
		try { dataRoot = FileSystem.Data?.GetFullPath( "/" ) ?? "(null)"; } catch { dataRoot = "(error)"; }
		var mountedRoot = FileSystem.Mounted is null ? "(null)" : "present";
		Log.Info( $"[overwatch] dataRoot={dataRoot} mounted={mountedRoot}" );

		Log.Info( IsInstalled
			? "[overwatch] content pack found in <sbox data>/overwatch"
			: "[overwatch] no content pack; run the converter and drop the output into <sbox data>/overwatch" );
	}

	protected override Task Mount( MountContext context )
	{
		if ( !ContentReady )
		{
			Log.Warning( "[overwatch] mounting without a content pack: models will not load" );
			IsMounted = true;
			return Task.CompletedTask;
		}

		// Publish every model in the pack so the game's mounted-content browser and spawn menu list them.
		var models = new[]
		{
			( Name: "reaper_body", Material: "materials/ow/body.vmat" ),
			( Name: "reaper_coat", Material: "materials/ow/coat.vmat" ),
			( Name: "tracer_body", Material: "materials/ow/tracer.vmat" ),
		};

		var published = 0;
		foreach ( var model in models )
		{
			if ( !OwMountContent.Exists( model.Name + ".obj" ) ) continue;
			context.Add( ResourceType.Model, model.Name, new OwModelLoader( model.Name, model.Material ) );
			published++;
		}

		if ( OwMountContent.Exists( "reaper_anim.anim.bin" ) )
		{
			context.Add( ResourceType.AnimationClip, "reaper_anim", new OwAnimLoader( "reaper_anim" ) );
			published++;
		}

		// Every converted map as a real mounted scene: the sandbox map picker lists them and starting a
		// game on one loads the geometry + colliders like any other map.
		foreach ( var map in OwMount.OwMapList.Maps )
		{
			context.Add( ResourceType.Scene, "maps/" + map.Scene + ".scene", new OwMount.OwMapLoader( map.File, map.Title ) );
			published++;
		}

		Log.Info( $"[overwatch] published {published} resources" );
		IsMounted = true;
		return Task.CompletedTask;
	}
}

/// <summary>Thin facade so game code does not have to know about the builder classes.</summary>
public static class OwMountContent
{
	public static bool Exists( string path ) => OwMount.OwContent.Exists( path );

	/// <summary>Builds a skinned model (geometry + 273 bone skeleton + CPU skinning) from the pack.</summary>
	public static OwMount.OwSkinned LoadSkinned( string name, string material = "materials/ow/body.vmat" )
	{
		return OwMount.OwSkinned.Build( name + ".obj", name + ".bones.json", name + ".skin.bin", material );
	}

	/// <summary>Builds a cloth that follows the skeleton (coat, sleeves, capes).</summary>
	public static OwMount.SkinCloth LoadCloth( string name, string material = "materials/ow/coat.vmat", float pinTopFraction = 0.12f )
	{
		return OwMount.SkinCloth.Build( name + ".obj", name + ".bones.json", name + ".skin.bin", material, pinTopFraction );
	}

	/// <summary>Loads a baked animation clip produced by <c>OwObj anim</c>.</summary>
	public static OwMount.OwAnim LoadAnim( string name ) => OwMount.OwAnim.Read( name + ".anim.bin" );
}




