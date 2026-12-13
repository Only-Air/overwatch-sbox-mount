using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace OwMount;

/// <summary>
/// Builds s&amp;box models at runtime from the geometry our converter produced out of the Overwatch
/// CASC (OBJ + bones.json). Everything here is data driven: no game assets live in this project.
///
/// Code that ships in an addon or a mount may not touch System.IO (the engine rejects it with
/// "Prohibited API"), so every file goes through <see cref="FileSystem.Mounted"/> /
/// <see cref="FileSystem.Data"/> instead. That is also why an Overwatch mount cannot read the CASC
/// directory itself: it can only see files the asset system or the data folder already exposes.
///
/// Coordinate notes, learned the hard way:
///  * .owmdl is Z up (Source convention). The OBJ files we write carry (Y, Z, X) because that is what
///    the s&amp;box OBJ importer wants, and it remaps (a,b,c) -&gt; (c,a,b). A runtime mesh has to do the
///    same remap itself, otherwise the model lies on its back.
///  * Bone positions from .owmdl are already model space, so they go through the same remap.
/// </summary>
public static class OwRuntime
{
	public sealed class BuildResult
	{
		public Model Model;
		public BBox Bounds;
		public int BoneCount;
		public int VertexCount;
		public int TriangleCount;
	}

	/// <summary>Builds a model out of one OBJ (mounted asset) plus the bones.json written next to it.</summary>
	public static BuildResult BuildFromObj( string objPath, string bonesPath, string materialPath = "materials/ow/body.vmat" )
	{
		var fs = FileSystem.Mounted;
		if ( !fs.FileExists( objPath ) ) throw new Exception( $"missing mounted file {objPath}" );

		var positions = new List<Vector3>();
		var normals = new List<Vector3>();
		var uvs = new List<Vector2>();
		var corners = new List<(int P, int N, int T)>();

		foreach ( var line in fs.ReadAllText( objPath ).Split( '\n' ) )
		{
			if ( line.Length < 2 ) continue;

			if ( line.StartsWith( "v " ) )
			{
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				positions.Add( new Vector3( Parse( p[3] ), Parse( p[1] ), Parse( p[2] ) ) );
			}
			else if ( line.StartsWith( "vn " ) )
			{
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				normals.Add( new Vector3( Parse( p[3] ), Parse( p[1] ), Parse( p[2] ) ) );
			}
			else if ( line.StartsWith( "vt " ) )
			{
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				uvs.Add( new Vector2( Parse( p[1] ), Parse( p[2] ) ) );
			}
			else if ( line.StartsWith( "f " ) )
			{
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				for ( var i = 1; i + 2 < p.Length; i++ )
				{
					for ( var k = 0; k < 3; k++ )
					{
						var parts = p[i + k].TrimEnd( '\r' ).Split( '/' );
						corners.Add( ( int.Parse( parts[0] ) - 1, int.Parse( parts[2] ) - 1, int.Parse( parts[1] ) - 1 ) );
					}
				}
			}
		}

		if ( corners.Count == 0 ) throw new Exception( $"no triangles in {objPath}" );

		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var p in positions ) { min = Vector3.Min( min, p ); max = Vector3.Max( max, p ); }
		var bounds = new BBox( min, max );

		var material = OwMaterials.Get( materialPath );
		var verts = new Vertex[corners.Count];
		var indices = new int[corners.Count];
		for ( var i = 0; i < corners.Count; i++ )
		{
			var c = corners[i];
			var uv = c.T >= 0 && c.T < uvs.Count ? uvs[c.T] : Vector2.Zero;
			verts[i] = new Vertex
			{
				Position = positions[c.P],
				Normal = c.N >= 0 && c.N < normals.Count ? normals[c.N] : Vector3.Up,
				Tangent = new Vector4( 1f, 0f, 0f, 1f ),
				Color = Color.White,
				TexCoord0 = new Vector4( uv.x, uv.y, 0f, 0f ),
				TexCoord1 = Vector4.Zero
			};
			indices[i] = i;
		}

		var mesh = new Mesh( material, MeshPrimitiveType.Triangles );
		mesh.CreateVertexBuffer( verts.Length, verts.AsSpan() );
		mesh.CreateIndexBuffer( indices.Length, indices.AsSpan() );
		mesh.AddSubMesh( material, 0, indices.Length, 0, verts.Length );
		mesh.Bounds = bounds;

		var builder = Model.Builder.WithName( System.IO.Path.GetFileNameWithoutExtension( objPath ) );
		builder.WithViewBounds( bounds );
		builder.WithHullBounds( bounds );

		var boneCount = 0;
		if ( fs.FileExists( bonesPath ) )
		{
			var names = new List<string>();
			using var doc = JsonDocument.Parse( fs.ReadAllText( bonesPath ) );
			foreach ( var bone in doc.RootElement.GetProperty( "bones" ).EnumerateArray() )
			{
				var name = bone.GetProperty( "name" ).GetString();
				var parent = bone.GetProperty( "parent" ).GetInt32();
				var pos = bone.GetProperty( "position" );
				var euler = bone.GetProperty( "euler" );

				var bpos = new Vector3( pos[2].GetSingle(), pos[0].GetSingle(), pos[1].GetSingle() );
				var rot = Rotation.From( new Angles( euler[1].GetSingle(), euler[2].GetSingle(), euler[0].GetSingle() ) );
				builder.AddBone( name, bpos, rot, parent >= 0 && parent < names.Count ? names[parent] : null );
				names.Add( name );
				boneCount++;
			}
		}

		builder.AddMaterialGroup( "default" );
		builder.AddMesh( mesh );

		return new BuildResult
		{
			Model = builder.Create(),
			Bounds = bounds,
			BoneCount = boneCount,
			VertexCount = corners.Count,
			TriangleCount = corners.Count / 3
		};
	}

	/// <summary>
	/// Writes a runtime model out as a compiled model (.vmdl_c) the asset system can load directly:
	/// MBUF/MDAT/CTRLS/DATA/RERL chunks with the skeleton, materials and vertex data inside. Write
	/// beside the project's assets from an editor tool, then load it by path like any other model.
	/// </summary>
	public static string SaveCompiled( Model model, string targetPath )
	{
		var bytes = model.SaveToVmdl();
		if ( bytes is null || bytes.Length == 0 ) throw new Exception( "SaveToVmdl produced nothing" );
		FileSystem.Data.WriteAllBytes( targetPath, bytes );
		return targetPath;
	}

	static float Parse( string s ) => float.Parse( s, System.Globalization.CultureInfo.InvariantCulture );
}
