using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace OwMount;

/// <summary>
/// Builds one model out of several OBJ submeshes, each with its own material. Overwatch models are split
/// per material (Tracer's body is 11 submeshes), so this is what multi-material support looks like:
/// one <see cref="Mesh"/> and one material per group, all sharing the model's bone list.
/// </summary>
public static class OwMulti
{
	public sealed class Part
	{
		public string Name;
		public string MaterialName;
		public Mesh Mesh;
		public int Corners;
	}

	public sealed class Result
	{
		public Model Model;
		public List<Part> Parts = new();
		public BBox Bounds;
	}

	/// <summary>
	/// Splits the OBJ at <paramref name="objPath"/> by its <c>o</c>/<c>usemtl</c> groups and assigns
	/// materials from <paramref name="materials"/> in order (the list wraps).
	/// </summary>
	public static Result Build( string objPath, string bonesPath, IReadOnlyList<string> materials )
	{
		var positions = new List<Vector3>();
		var normals = new List<Vector3>();
		var uvs = new List<Vector2>();

		var groupNames = new List<string>();
		var groupFaces = new List<List<(int P, int N, int T)>>();
		var current = -1;

		foreach ( var raw in OwContent.ReadText( objPath ).Split( '\n' ) )
		{
			var line = raw.TrimEnd( '\r' );
			if ( line.Length < 2 ) continue;

			if ( line.StartsWith( "o " ) )
			{
				groupNames.Add( line.Substring( 2 ).Trim() );
				groupFaces.Add( new List<(int, int, int)>() );
				current = groupNames.Count - 1;
			}
			else if ( line.StartsWith( "v " ) )
			{
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				positions.Add( new Vector3( F( p[3] ), F( p[1] ), F( p[2] ) ) );
			}
			else if ( line.StartsWith( "vn " ) )
			{
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				normals.Add( new Vector3( F( p[3] ), F( p[1] ), F( p[2] ) ) );
			}
			else if ( line.StartsWith( "vt " ) )
			{
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				uvs.Add( new Vector2( F( p[1] ), F( p[2] ) ) );
			}
			else if ( line.StartsWith( "f " ) && current >= 0 )
			{
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				var faces = groupFaces[current];
				for ( var i = 1; i + 2 < p.Length; i++ )
					for ( var k = 0; k < 3; k++ )
					{
						var parts = p[i + k].Split( '/' );
						faces.Add( ( int.Parse( parts[0] ) - 1, int.Parse( parts[2] ) - 1, int.Parse( parts[1] ) - 1 ) );
					}
			}
		}

		if ( groupNames.Count == 0 ) throw new Exception( $"{objPath}: no groups" );

		var result = new Result();
		var builder = Model.Builder.WithName( "ow_multi" );

		// Bounds over everything, so the model has sane view/hull bounds.
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var p in positions ) { min = Vector3.Min( min, p ); max = Vector3.Max( max, p ); }
		result.Bounds = new BBox( min, max );
		builder.WithViewBounds( result.Bounds );
		builder.WithHullBounds( result.Bounds );

		// Bones shared by every part.
		var names = new List<string>();
		if ( OwContent.Exists( bonesPath ) )
		{
			using var doc = JsonDocument.Parse( OwContent.ReadText( bonesPath ) );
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
			}
		}

		builder.AddMaterialGroup( "default" );

		for ( var g = 0; g < groupNames.Count; g++ )
		{
			var faces = groupFaces[g];
			if ( faces.Count == 0 ) continue;

			var materialPath = materials[g % materials.Count];
			var material = OwMaterials.Get( materialPath );

			// Compact this group's corners into its own vertex buffer.
			var map = new Dictionary<(int, int, int), int>();
			var verts = new List<Vertex>();
			var indices = new List<int>();

			foreach ( var (p, n, t) in faces )
			{
				if ( !map.TryGetValue( ( p, n, t ), out var index ) )
				{
					var uv = t >= 0 && t < uvs.Count ? uvs[t] : Vector2.Zero;
					index = verts.Count;
					map[( p, n, t )] = index;
					verts.Add( new Vertex
					{
						Position = positions[p],
						Normal = n >= 0 && n < normals.Count ? normals[n] : Vector3.Up,
						Tangent = new Vector4( 1f, 0f, 0f, 1f ),
						Color = Color.White,
						TexCoord0 = new Vector4( uv.x, uv.y, 0f, 0f ),
						TexCoord1 = Vector4.Zero
					} );
				}
				indices.Add( index );
			}

			var partMin = new Vector3( float.MaxValue );
			var partMax = new Vector3( float.MinValue );
			foreach ( var v in verts ) { partMin = Vector3.Min( partMin, v.Position ); partMax = Vector3.Max( partMax, v.Position ); }

			var mesh = new Mesh( material, MeshPrimitiveType.Triangles );
			mesh.CreateVertexBuffer( verts.Count, verts.ToArray().AsSpan() );
			mesh.CreateIndexBuffer( indices.Count, indices.ToArray().AsSpan() );
			mesh.AddSubMesh( material, 0, indices.Count, 0, verts.Count );
			mesh.Bounds = new BBox( partMin, partMax );

			builder.AddMesh( mesh );
			result.Parts.Add( new Part
			{
				Name = groupNames[g],
				MaterialName = materialPath,
				Mesh = mesh,
				Corners = indices.Count
			} );
		}

		result.Model = builder.Create();
		return result;
	}

	static float F( string s ) => float.Parse( s, System.Globalization.CultureInfo.InvariantCulture );
}
