using System;
using System.Collections.Generic;

namespace OwMount;

/// <summary>
/// Materials and texture scale for the runtime-built models.
///
/// Two things a mount has to do for itself that an ordinary addon does not:
///
/// 1. A mount deploys as a single DLL. The .vmat/.png files that live in the mount project's Assets
///    folder are not part of that DLL, so <c>Material.Load( "materials/ow/body.vmat" )</c> resolves to
///    nothing inside the game and every mesh renders untextured. The albedo PNGs therefore travel in
///    the content pack and the material is created in code with <c>shaders/standard.vfx</c>, the same
///    shader the .vmat files use.
/// 2. Overwatch geometry is authored in metres, while s&amp;box works in Source units (a stock citizen
///    model is 71.7 units tall). Models built straight from the OBJ come out ~39x too small, so every
///    position is multiplied by <see cref="MetersToUnits"/>.
/// </summary>
public static class OwMaterials
{
	/// <summary>1 metre in s&amp;box units (inches): 1.84 m of Reaper becomes 72.5 units.</summary>
	public const float MetersToUnits = 39.37008f;

	/// <summary>Material path used by the models -> content pack entry that carries its albedo.</summary>
	static readonly Dictionary<string, string> Albedo = new()
	{
		["materials/ow/body.vmat"] = "reaper_body",
		["materials/ow/coat.vmat"] = "reaper_coat",
		["materials/ow/tracer.vmat"] = "tracer_body",
	};

	static readonly Dictionary<string, Material> Cache = new();
	static readonly object CacheLock = new();

	/// <summary>Material for a model, textured from the content pack. Never returns null.</summary>
	public static Material Get( string materialPath )
	{
		lock ( CacheLock )
		{
			if ( Cache.TryGetValue( materialPath, out var cached ) && cached is not null && cached.IsValid && !cached.IsError )
				return cached;

			// The compiled .vmat that ships with the mount (mounts/<ident>/Assets/materials/ow/*.vmat_c) is
			// the good one: it carries the right shader and the compiled albedo texture next to it.
			var asset = Material.Load( materialPath );
			if ( asset is not null && asset.IsValid && !asset.IsError && asset.ShaderName is not null && !asset.ShaderName.Contains( "error" ) )
			{
				Cache[materialPath] = asset;
				return asset;
			}

			var name = "materials/ow/" + StripExtension( materialPath ) + ".vmat";
			// "shaders/standard.vfx" (what the .vmat files use) cannot be created at runtime: the
			// material comes back valid but draws nothing. The plain standard shader does draw, and its
			// albedo slot is g_tColor (TextureColor is ignored, which renders the missing-material check).
			var material = Material.Create( name, "shaders/standard.shader", anonymous: false );
			if ( material is null || !material.IsValid || material.IsError )
			{
				Log.Warning( $"[overwatch] could not create {name}, using the engine default material" );
				material = Material.Load( "materials/default/default_color.tga" );
				Cache[materialPath] = material;
				return material;
			}

			var albedo = Albedo.TryGetValue( materialPath, out var model ) ? model : null;
			var texture = LoadAlbedo( albedo );
			if ( texture is not null )
			{
				material.Set( "g_tColor", texture );
				material.Set( "g_vColorTint", new Vector4( 1f, 1f, 1f, 1f ) );
			}
			else Log.Warning( $"[overwatch] no albedo for {materialPath}; the model stays untextured" );

			Cache[materialPath] = material;
			return material;
		}
	}

	static Texture LoadAlbedo( string model )
	{
		var candidates = new List<string>();
		if ( !string.IsNullOrEmpty( model ) ) candidates.Add( model + ".albedo.png" );
		candidates.Add( "albedo.png" );

		foreach ( var candidate in candidates )
		{
			if ( !OwContent.Exists( candidate ) ) continue;
			try
			{
				var bitmap = Bitmap.CreateFromBytes( OwContent.ReadBytes( candidate ) );
				if ( bitmap is null )
				{
					Log.Warning( $"[overwatch] {candidate} did not decode" );
					continue;
				}

				var texture = Texture.Create( bitmap.Width, bitmap.Height )
					.WithName( candidate )
					.WithData<Color32>( bitmap.GetPixels32() )
					.WithMips()
					.Finish();

				if ( texture is null || !texture.IsValid || texture.IsError )
				{
					Log.Warning( $"[overwatch] texture {candidate} could not be built" );
					continue;
				}

				Log.Info( $"[overwatch] albedo {candidate} {bitmap.Width}x{bitmap.Height}" );
				return texture;
			}
			catch ( Exception e )
			{
				Log.Warning( $"[overwatch] texture {candidate}: {e.Message}" );
			}
		}

		return null;
	}

	/// <summary>"materials/ow/body.vmat" -> "body".</summary>
	static string StripExtension( string path )
	{
		var slash = path.LastIndexOf( '/' );
		var name = slash >= 0 ? path[(slash + 1)..] : path;
		return name.EndsWith( ".vmat", StringComparison.OrdinalIgnoreCase ) ? name[..^5] : name;
	}
}
