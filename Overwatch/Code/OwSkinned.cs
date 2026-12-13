using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace OwMount;

/// <summary>
/// A model we can re-skin on the CPU: the OBJ corners, the bone weights that came out of the .owmdl
/// (via the converter's .skin.bin), and the bind pose of every bone. Call <see cref="Apply"/> with a
/// pose and the mesh buffer is rewritten in place; that is the one path the engine honours for meshes
/// we build at runtime (see SKINNING-NOTES.md).
/// </summary>
public sealed class OwSkinned
{
	public Model Model;
	public Mesh Mesh;
	public Vertex[] BaseVerts;
	public Vector3[] BindPositions;
	public Vector3[] BindWorldPositions;
	public Rotation[] BindWorldRotations;
	public Rotation[] BindRotations;
	public string[] BoneNames;
	public int[] BoneParents;
	public string[] GroupNames;
	public int[] CornerGroup;

	// Flattened four influences per corner.
	public ushort[] BoneIndex;
	public float[] BoneWeight;

	public int CornerCount => BaseVerts?.Length ?? 0;
	public int BoneCount => BoneNames?.Length ?? 0;

	/// <summary>Reads obj + bones.json + skin.bin from the mounted assets and builds the model.</summary>
	public static OwSkinned Build( string objPath, string bonesPath, string skinPath, string materialPath = "materials/ow/body.vmat" )
	{

		// --- geometry (same (a,b,c) -> (c,a,b) remap the OBJ importer does for us) ---
		var positions = new List<Vector3>();
		var normals = new List<Vector3>();
		var uvs = new List<Vector2>();
		var corners = new List<(int P, int N, int T)>();
		var groupNames = new List<string>();
		var groupHasFaces = new List<bool>();
		var cornerGroup = new List<int>();
		var currentGroup = -1;

		foreach ( var raw in OwContent.ReadText( objPath ).Split( '\n' ) )
		{
			var line = raw.TrimEnd( '\r' );
			if ( line.Length < 2 ) continue;
			if ( line.StartsWith( "o " ) )
			{
				groupNames.Add( line.Substring( 2 ).Trim() );
				groupHasFaces.Add( false );
				currentGroup = groupNames.Count - 1;
			}
			else if ( line.StartsWith( "usemtl " ) )
			{
				// our own exporter writes "o X" then "usemtl mat_X" for the same submesh: a usemtl that
				// arrives before any face just names the group it belongs to
				if ( currentGroup >= 0 && !groupHasFaces[currentGroup] )
					groupNames[currentGroup] = line.Substring( 7 ).Trim();
				else
				{
					groupNames.Add( line.Substring( 7 ).Trim() );
					groupHasFaces.Add( false );
					currentGroup = groupNames.Count - 1;
				}
			}
			else if ( line.StartsWith( "v " ) )
			{
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				positions.Add( new Vector3( F( p[3] ), F( p[1] ), F( p[2] ) ) * OwMaterials.MetersToUnits );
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
			else if ( line.StartsWith( "f " ) )
			{
				if ( currentGroup >= 0 && currentGroup < groupHasFaces.Count ) groupHasFaces[currentGroup] = true;
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				for ( var i = 1; i + 2 < p.Length; i++ )
					for ( var k = 0; k < 3; k++ )
					{
						var parts = p[i + k].Split( '/' );
						corners.Add( ( int.Parse( parts[0] ) - 1, int.Parse( parts[2] ) - 1, int.Parse( parts[1] ) - 1 ) );
						cornerGroup.Add( currentGroup );
					}
			}
		}

		if ( corners.Count == 0 ) throw new Exception( $"{objPath}: no geometry" );

		// --- skeleton ---
		var names = new List<string>();
		var parents = new List<int>();
		var bindPositions = new List<Vector3>();
		var bindRotations = new List<Rotation>();

		using ( var doc = JsonDocument.Parse( OwContent.ReadText( bonesPath ) ) )
		{
			foreach ( var bone in doc.RootElement.GetProperty( "bones" ).EnumerateArray() )
			{
				var pos = bone.GetProperty( "position" );
				var euler = bone.GetProperty( "euler" );
				names.Add( bone.GetProperty( "name" ).GetString() );
				parents.Add( bone.GetProperty( "parent" ).GetInt32() );
				bindPositions.Add( new Vector3( pos[2].GetSingle(), pos[0].GetSingle(), pos[1].GetSingle() ) * OwMaterials.MetersToUnits );
				bindRotations.Add( Rotation.From( new Angles( euler[1].GetSingle(), euler[2].GetSingle(), euler[0].GetSingle() ) ) );
			}
		}

		// --- skin weights ---
		var skinBytes = OwContent.ReadBytes( skinPath ).ToArray();
		var vertexCount = ParseSkin( skinBytes, out var weightVertexCount, out var perVertexIndex, out var perVertexWeight );
		if ( weightVertexCount != positions.Count )
			throw new Exception( $"skin.bin has {weightVertexCount} vertices but the OBJ has {positions.Count}" );

		var rig = new OwSkinned
		{
			BoneNames = names.ToArray(),
			BoneParents = parents.ToArray(),
			BindPositions = bindPositions.ToArray(),
			BindRotations = bindRotations.ToArray(),
			BoneIndex = new ushort[corners.Count * 4],
			BoneWeight = new float[corners.Count * 4],
			BaseVerts = new Vertex[corners.Count],
			GroupNames = groupNames.ToArray(),
			CornerGroup = cornerGroup.ToArray()
		};

		// .owmdl bone positions are local to the parent, so walk the hierarchy once to get the bind pose
		// in model space. Everything we do later (pivots, height based weights) needs world space.
		rig.BindWorldPositions = new Vector3[names.Count];
		rig.BindWorldRotations = new Rotation[names.Count];
		for ( var i = 0; i < names.Count; i++ )
		{
			var parent = parents[i];
			if ( parent < 0 || parent >= i )
			{
				rig.BindWorldPositions[i] = bindPositions[i];
				rig.BindWorldRotations[i] = bindRotations[i];
			}
			else
			{
				rig.BindWorldPositions[i] = rig.BindWorldPositions[parent] + rig.BindWorldRotations[parent] * bindPositions[i];
				rig.BindWorldRotations[i] = rig.BindWorldRotations[parent] * bindRotations[i];
			}
		}

		for ( var i = 0; i < corners.Count; i++ )
		{
			var c = corners[i];
			var uv = c.T >= 0 && c.T < uvs.Count ? uvs[c.T] : Vector2.Zero;
			rig.BaseVerts[i] = new Vertex
			{
				Position = positions[c.P],
				Normal = c.N >= 0 && c.N < normals.Count ? normals[c.N] : Vector3.Up,
				Tangent = new Vector4( 1f, 0f, 0f, 1f ),
				Color = Color.White,
				TexCoord0 = new Vector4( uv.x, uv.y, 0f, 0f ),
				TexCoord1 = Vector4.Zero
			};

			for ( var k = 0; k < 4; k++ )
			{
				rig.BoneIndex[i * 4 + k] = perVertexIndex[c.P * 4 + k];
				rig.BoneWeight[i * 4 + k] = perVertexWeight[c.P * 4 + k];
			}
		}

		// --- mesh + model ---
		// The .vmat in the mount project is not deployed with the DLL, so the material is built in code
		// from the albedo that travels in the content pack (see OwMaterials).
		var material = OwMaterials.Get( materialPath );
		var indices = new int[corners.Count];
		for ( var i = 0; i < indices.Length; i++ ) indices[i] = i;

		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var v in rig.BaseVerts ) { min = Vector3.Min( min, v.Position ); max = Vector3.Max( max, v.Position ); }
		var bounds = new BBox( min, max );

		var mesh = new Mesh( material, MeshPrimitiveType.Triangles );
		mesh.CreateVertexBuffer( rig.BaseVerts.Length, rig.BaseVerts.AsSpan() );
		mesh.CreateIndexBuffer( indices.Length, indices.AsSpan() );
		mesh.AddSubMesh( material, 0, indices.Length, 0, rig.BaseVerts.Length );
		mesh.Bounds = bounds;
		rig.Mesh = mesh;

		var builder = Model.Builder.WithName( "ow_skinned_" + vertexCount );
		builder.WithViewBounds( bounds );
		builder.WithHullBounds( bounds );
		for ( var i = 0; i < names.Count; i++ )
			builder.AddBone( names[i], bindPositions[i], bindRotations[i], parents[i] >= 0 && parents[i] < i ? names[parents[i]] : null );
		builder.AddMaterialGroup( "default" );
		builder.AddMesh( mesh );
		rig.Model = builder.Create();

		return rig;
	}

	/// <summary>
	/// The mesh plus a skeleton of anchor bones spread over the body, in the packed byte layout the
	/// engine's skinned renderer accepts. Ready to hand to <c>Model.SaveToVmdl()</c>.
	/// </summary>
	public sealed class OwAnchoredExport
	{
		public SkinVertexA[] Verts;
		public int[] Indices;
		public Model Model;
		public Vector3[] Anchors;
		public string[] BoneNames;
		public List<OwAnchoredPart> Parts = new();
	}

	/// <summary>
	/// Rebuilds the mesh with <paramref name="anchorCount"/> bones spread over the body and every corner
	/// rigid to its nearest anchor (weight 1.0).
	///
	/// Why the skeleton has to span the mesh: the engine takes a skinned model's culling bounds from its
	/// bones, not from the mesh. With a single bone at the origin the renderer's bounds collapse to a point
	/// at the prop's pivot, so the prop vanishes the moment that point leaves the view - walk up to the
	/// model, look at its chest, and it is gone while the collider stays. Anchors over the whole body keep
	/// the bounds roughly equal to the mesh.
	///
	/// Skinning stays an identity transform: every anchor is exported at its bind position, so a corner
	/// weighted 1.0 to an anchor lands exactly where the OBJ put it.
	/// </summary>
	public OwAnchoredExport BuildAnchored( string materialPath = "materials/ow/body.vmat", int anchorCount = 32, bool flipWinding = false, bool flipNormals = false, IReadOnlyDictionary<int, string> groupMaterials = null )
	{
		var points = new Vector3[BaseVerts.Length];
		for ( var i = 0; i < points.Length; i++ ) points[i] = BaseVerts[i].Position;

		var anchors = ClusterAnchors( points, anchorCount );
		var names = new string[anchors.Length];
		for ( var i = 0; i < anchors.Length; i++ ) names[i] = "anchor_" + i;

		var verts = new SkinVertexA[BaseVerts.Length];
		for ( var i = 0; i < verts.Length; i++ )
		{
			var source = BaseVerts[i];
			var nearest = (byte) NearestAnchor( anchors, source.Position );
			verts[i] = new SkinVertexA
			{
				Position = source.Position,
				Normal = flipNormals ? -source.Normal : source.Normal,
				Tangent = source.Tangent,
				Color = new Color32( 255, 255, 255, 255 ),
				TexCoord0 = source.TexCoord0,
				TexCoord1 = source.TexCoord1,
				BlendIndices = new Color32( nearest, 0, 0, 0 ),
				BlendWeight = new Color32( 255, 0, 0, 0 )
			};
		}

		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var p in points ) { min = Vector3.Min( min, p ); max = Vector3.Max( max, p ); }
		var bounds = new BBox( min, max );

		var builder = Model.Builder.WithName( "ow_anchored_" + anchors.Length );
		builder.WithViewBounds( bounds );
		builder.WithHullBounds( bounds );
		builder.AddBone( "root", Vector3.Zero, Rotation.Identity, null );
		for ( var i = 0; i < anchors.Length; i++ )
			builder.AddBone( names[i], anchors[i], Rotation.Identity, "root" );
		builder.AddMaterialGroup( "default" );

		var parts = new List<OwAnchoredPart>();

		// One mesh per OBJ group, each with its own material. Corners are written group by group, so the
		// corners of a group are a contiguous run and can be sliced straight out of the vertex list.
		var groupCount = GroupNames?.Length ?? 0;
		if ( groupMaterials is null || groupCount == 0 )
		{
			parts.Add( AddPart( builder, verts, 0, verts.Length, materialPath, flipWinding, bounds ) );
		}
		else
		{
			var start = 0;
			for ( var g = 0; g < groupCount && start < verts.Length; g++ )
			{
				var end = start;
				while ( end < verts.Length && CornerGroup[end] == g ) end++;
				if ( end == start ) continue;

				groupMaterials.TryGetValue( g, out var groupMaterial );
				parts.Add( AddPart( builder, verts, start, end - start, string.IsNullOrEmpty( groupMaterial ) ? materialPath : groupMaterial, flipWinding, bounds ) );
				start = end;
			}
		}

		return new OwAnchoredExport
		{
			Verts = verts,
			Indices = parts.Count > 0 ? parts[0].Indices : Array.Empty<int>(),
			Model = builder.Create(),
			Anchors = anchors,
			BoneNames = names,
			Parts = parts
		};
	}

	public sealed class OwAnchoredPart
	{
		public string Material;
		public Mesh Mesh;
		public int[] Indices;
		public int Corners;
	}

	OwAnchoredPart AddPart( ModelBuilder builder, SkinVertexA[] all, int start, int count, string materialPath, bool flipWinding, BBox bounds )
	{
		var slice = new SkinVertexA[count];
		Array.Copy( all, start, slice, 0, count );

		var indices = new int[count];
		for ( var i = 0; i < indices.Length; i++ ) indices[i] = i;
		if ( flipWinding )
			for ( var i = 0; i + 2 < indices.Length; i += 3 ) (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);

		var material = OwMaterials.Get( materialPath );
		var mesh = new Mesh( material, MeshPrimitiveType.Triangles );
		mesh.CreateVertexBuffer( slice.Length, slice.AsSpan() );
		mesh.CreateIndexBuffer( indices.Length, indices.AsSpan() );
		mesh.AddSubMesh( material, 0, indices.Length, 0, slice.Length );
		mesh.Bounds = bounds;
		builder.AddMesh( mesh );

		return new OwAnchoredPart { Material = materialPath, Mesh = mesh, Indices = indices, Corners = count };
	}

	/// <summary>Deterministic k-means over the corners: seed on a grid, then settle onto the surface.</summary>
	static Vector3[] ClusterAnchors( Vector3[] points, int count )
	{
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var p in points ) { min = Vector3.Min( min, p ); max = Vector3.Max( max, p ); }
		var size = max - min;

		// tall models (a hero) want more layers up the body than columns across it
		var nx = size.x >= size.y ? 2 : 1;
		var ny = size.y > size.x ? 2 : 1;
		var nz = Math.Max( 1, count / ( nx * ny ) );

		var centers = new List<Vector3>();
		for ( var x = 0; x < nx; x++ )
			for ( var y = 0; y < ny; y++ )
				for ( var z = 0; z < nz; z++ )
					centers.Add( new Vector3(
						min.x + size.x * ( x + 0.5f ) / nx,
						min.y + size.y * ( y + 0.5f ) / ny,
						min.z + size.z * ( z + 0.5f ) / nz ) );

		var sums = new Vector3[centers.Count];
		var counts = new int[centers.Count];

		for ( var iteration = 0; iteration < 12; iteration++ )
		{
			Array.Clear( sums, 0, sums.Length );
			Array.Clear( counts, 0, counts.Length );

			foreach ( var p in points )
			{
				var nearest = NearestAnchor( centers, p );
				sums[nearest] += p;
				counts[nearest]++;
			}

			var moved = 0f;
			for ( var i = 0; i < centers.Count; i++ )
			{
				if ( counts[i] == 0 ) continue;                 // keep the grid position, still a fine anchor
				var next = sums[i] / counts[i];
				moved = MathF.Max( moved, ( next - centers[i] ).Length );
				centers[i] = next;
			}
			if ( moved < 0.01f ) break;
		}

		return centers.ToArray();
	}

	static int NearestAnchor( IReadOnlyList<Vector3> centers, Vector3 point )
	{
		var best = 0;
		var bestDistance = float.MaxValue;
		for ( var i = 0; i < centers.Count; i++ )
		{
			var distance = ( centers[i] - point ).LengthSquared;
			if ( distance >= bestDistance ) continue;
			bestDistance = distance;
			best = i;
		}
		return best;
	}

	/// <summary>
	/// Skins with full world transforms: v' = W.pos + W.rot * (B.rot鈦宦?* (v 鈭?B.pos)).
	/// This is the general form, so animations that translate as well as rotate work.
	/// </summary>
	public BBox ApplyWorld( Transform[] world )
	{
		var verts = new Vertex[BaseVerts.Length];
		for ( var i = 0; i < verts.Length; i++ )
		{
			var source = BaseVerts[i];
			var position = Vector3.Zero;
			var normal = Vector3.Zero;

			for ( var k = 0; k < 4; k++ )
			{
				var weight = BoneWeight[i * 4 + k];
				if ( weight <= 0f ) continue;
				var bone = BoneIndex[i * 4 + k];
				var bindPosition = BindWorldPositions[bone];
				var bindRotation = BindWorldRotations[bone];
				var pose = bone < world.Length ? world[bone] : new Transform( bindPosition, bindRotation, Vector3.One );

				var local = bindRotation.Inverse * ( source.Position - bindPosition );
				position += ( pose.Position + pose.Rotation * local ) * weight;
				normal += ( pose.Rotation * ( bindRotation.Inverse * source.Normal ) ) * weight;
			}

			verts[i] = source;
			verts[i].Position = position;
			verts[i].Normal = normal.LengthSquared > 1e-8f ? normal.Normal : source.Normal;
		}

		return Upload( verts );
	}

	BBox Upload( Vertex[] verts )
	{
		Mesh.SetVertexBufferData( verts.AsSpan() );

		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var v in verts ) { min = Vector3.Min( min, v.Position ); max = Vector3.Max( max, v.Position ); }
		var bounds = new BBox( min, max );
		Mesh.Bounds = bounds;
		return bounds;
	}

	/// <summary>Pose with one rotation per bone, applied about that bone's own bind position.</summary>
	public BBox Apply( Rotation[] boneRotations )
	{
		var verts = new Vertex[BaseVerts.Length];
		for ( var i = 0; i < verts.Length; i++ )
		{
			var source = BaseVerts[i];
			var position = Vector3.Zero;
			var normal = Vector3.Zero;

			for ( var k = 0; k < 4; k++ )
			{
				var weight = BoneWeight[i * 4 + k];
				if ( weight <= 0f ) continue;
				var bone = BoneIndex[i * 4 + k];
				var rot = bone < boneRotations.Length ? boneRotations[bone] : Rotation.Identity;
				var pivot = BindWorldPositions[bone];
				position += ( pivot + rot * ( source.Position - pivot ) ) * weight;
				normal += ( rot * source.Normal ) * weight;
			}

			verts[i] = source;
			verts[i].Position = position;
			verts[i].Normal = normal.LengthSquared > 1e-8f ? normal.Normal : source.Normal;
		}

		Mesh.SetVertexBufferData( verts.AsSpan() );

		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var v in verts ) { min = Vector3.Min( min, v.Position ); max = Vector3.Max( max, v.Position ); }
		var bounds = new BBox( min, max );
		Mesh.Bounds = bounds;
		return bounds;
	}

	/// <summary>A twist about the model's up axis, increasing with bone height: easy to see in a screenshot.</summary>
	public Rotation[] Twist( float degrees, float baseHeight = 0.9f, float topHeight = 1.85f )
	{
		// Heights are passed in metres, bone positions are in engine units.
		baseHeight *= OwMaterials.MetersToUnits;
		topHeight *= OwMaterials.MetersToUnits;

		var rotations = new Rotation[BoneCount];
		for ( var i = 0; i < BoneCount; i++ )
		{
			var t = ( BindWorldPositions[i].z - baseHeight ) / MathF.Max( 0.01f, topHeight - baseHeight );
			t = Math.Clamp( t, 0f, 1f );
			rotations[i] = Rotation.FromAxis( Vector3.Up, degrees * t );
		}
		return rotations;
	}

	/// <summary>Rotates one bone (and only that bone) by name, for targeted tests.</summary>
	public Rotation[] PoseBone( string boneName, Rotation rotation )
	{
		var rotations = new Rotation[BoneCount];
		for ( var i = 0; i < BoneCount; i++ ) rotations[i] = Rotation.Identity;
		var index = Array.IndexOf( BoneNames, boneName );
		if ( index >= 0 ) rotations[index] = rotation;
		return rotations;
	}

	static int ParseSkin( byte[] bytes, out int vertexCount, out ushort[] indices, out float[] weights )
	{
		var magic = System.Text.Encoding.ASCII.GetString( bytes, 0, 8 );
		if ( magic != "OWSKIN01" ) throw new Exception( "bad skin.bin magic: " + magic );

		var offset = 8;
		var boneCount = BitConverter.ToUInt32( bytes, offset ); offset += 4;
		vertexCount = (int) BitConverter.ToUInt32( bytes, offset ); offset += 4;
		var meshCount = BitConverter.ToUInt32( bytes, offset ); offset += 4;

		for ( var m = 0; m < meshCount; m++ )
		{
			offset += 4 + 4 + 4 + 8;                    // vertexStart, vertexCount, triangles, material
			var nameLength = BitConverter.ToUInt16( bytes, offset ); offset += 2 + nameLength;
		}

		indices = new ushort[vertexCount * 4];
		for ( var i = 0; i < indices.Length; i++ ) { indices[i] = BitConverter.ToUInt16( bytes, offset ); offset += 2; }

		weights = new float[vertexCount * 4];
		for ( var i = 0; i < weights.Length; i++ ) { weights[i] = BitConverter.ToSingle( bytes, offset ); offset += 4; }

		return (int) boneCount;
	}

	static float F( string s ) => float.Parse( s, System.Globalization.CultureInfo.InvariantCulture );
}



