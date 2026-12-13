using System;
using System.Collections.Generic;

namespace Overwatch;

/// <summary>
/// Publishes the content pack as mount resources. Without these the mount shows up in the game's
/// "mounted game content" list with zero items - the resources are what the browser and the spawn menu
/// actually list. Each loader builds its model on demand from the pack (geometry + 273 bone skeleton).
/// </summary>
public sealed class OwModelLoader : ResourceLoader<OverwatchMount>
{
	readonly string name;
	readonly string material;

	public OwModelLoader( string name, string material )
	{
		this.name = name;
		this.material = material;
	}

	protected override object Load()
	{
		// Prefer the compiled model shipped inside the mount (mounts/<ident>/Assets/models/ow/*.vmdl_c).
		// A real model asset is what the sandbox spawn menu needs: it spawns props with a
		// SkinnedModelRenderer, and that renderer draws nothing for an in-memory model (no asset path and
		// no skin attributes), which is why spawned heroes were invisible while their collider was there.
		// The exported model binds every vertex to a single root bone, so it draws in bind pose.
		var assetPath = "models/ow/" + name + ".vmdl";
		var compiled = Model.Load( assetPath );
		if ( compiled is not null && compiled.IsValid && !compiled.IsError && compiled.ResourcePath == assetPath )
			return compiled;

		var rig = OwMount.OwSkinned.Build( name + ".obj", name + ".bones.json", name + ".skin.bin", material );
		return rig.Model;
	}
}

/// <summary>Publishes a baked animation clip as a mount resource.</summary>
public sealed class OwAnimLoader : ResourceLoader<OverwatchMount>
{
	readonly string name;

	public OwAnimLoader( string name ) => this.name = name;

	protected override object Load() => OwMount.OwAnim.Read( name + ".anim.bin" );
}

