using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace OwMount;

/// <summary>
/// Cloth driven by the skeleton: every point is pulled towards the position its bone weights say it
/// should be in (that is the "anchor"), while verlet + distance constraints + gravity let it lag and
/// swing behind. This is the combination that makes a coat follow an animated body without looking
/// like a rigid shell.
/// </summary>
public sealed class SkinCloth
{
	public Mesh Mesh;
	public Model Model;

	// Welded geometry (welding is what makes the edges form a connected sheet).
	public Vector3[] BindPositions;
	public Vector3[] Normals;
	public Vector2[] Uvs;
	public int[] Triangles;
	public int[] A, B;
	public float[] RestLength;

	// Four influences per welded point.
	public ushort[] BoneIndex;
	public float[] BoneWeight;

	// Skeleton, in model space.
	public string[] BoneNames;
	public int[] BoneParents;
	public Vector3[] BindWorldPositions;
	public Rotation[] BindWorldRotations;

	// Simulation state.
	public Vector3[] Positions;
	public Vector3[] Previous;
	public Vector3[] Targets;
	public bool[] Pinned;

	public int PointCount => BindPositions?.Length ?? 0;
	public int BoneCount => BoneNames?.Length ?? 0;
	public int ConstraintCount => A?.Length ?? 0;
	public int PinnedCount => Pinned?.Count( p => p ) ?? 0;

	/// <summary>Reads obj + bones.json + skin.bin from the mounted assets and welds it into a cloth sheet.</summary>
	public static SkinCloth Build( string objPath, string bonesPath, string skinPath, string materialPath = "materials/ow/coat.vmat", float pinTopFraction = 0.12f )
	{

		var positions = new List<Vector3>();
		var normals = new List<Vector3>();
		var uvs = new List<Vector2>();
		var corners = new List<(int P, int N, int T)>();

		foreach ( var raw in OwContent.ReadText( objPath ).Split( '\n' ) )
		{
			var line = raw.TrimEnd( '\r' );
			if ( line.Length < 2 ) continue;
			if ( line.StartsWith( "v " ) )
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
			else if ( line.StartsWith( "f " ) )
			{
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				for ( var i = 1; i + 2 < p.Length; i++ )
					for ( var k = 0; k < 3; k++ )
					{
						var parts = p[i + k].Split( '/' );
						corners.Add( ( int.Parse( parts[0] ) - 1, int.Parse( parts[2] ) - 1, int.Parse( parts[1] ) - 1 ) );
					}
			}
		}

		// Skeleton.
		var names = new List<string>();
		var parents = new List<int>();
		var localPositions = new List<Vector3>();
		var localRotations = new List<Rotation>();
		using ( var doc = JsonDocument.Parse( OwContent.ReadText( bonesPath ) ) )
		{
			foreach ( var bone in doc.RootElement.GetProperty( "bones" ).EnumerateArray() )
			{
				var pos = bone.GetProperty( "position" );
				var euler = bone.GetProperty( "euler" );
				names.Add( bone.GetProperty( "name" ).GetString() );
				parents.Add( bone.GetProperty( "parent" ).GetInt32() );
				localPositions.Add( new Vector3( pos[2].GetSingle(), pos[0].GetSingle(), pos[1].GetSingle() ) );
				localRotations.Add( Rotation.From( new Angles( euler[1].GetSingle(), euler[2].GetSingle(), euler[0].GetSingle() ) ) );
			}
		}

		// Skin weights (per OBJ vertex).
		var bytes = OwContent.ReadBytes( skinPath ).ToArray();
		var offset = 8;
		offset += 4;                                          // bone count
		var vertexCount = (int) BitConverter.ToUInt32( bytes, offset ); offset += 4;
		var meshCount = BitConverter.ToUInt32( bytes, offset ); offset += 4;
		for ( var m = 0; m < meshCount; m++ )
		{
			offset += 4 + 4 + 4 + 8;
			var nameLength = BitConverter.ToUInt16( bytes, offset ); offset += 2 + nameLength;
		}
		var skinIndex = new ushort[vertexCount * 4];
		for ( var i = 0; i < skinIndex.Length; i++ ) { skinIndex[i] = BitConverter.ToUInt16( bytes, offset ); offset += 2; }
		var skinWeight = new float[vertexCount * 4];
		for ( var i = 0; i < skinWeight.Length; i++ ) { skinWeight[i] = BitConverter.ToSingle( bytes, offset ); offset += 4; }

		// Weld corners into points, keeping the first corner's uv/normal/weights.
		var lookup = new Dictionary<(int, int, int), int>();
		var remap = new int[positions.Count];
		var weldedPositions = new List<Vector3>();
		var weldedNormals = new List<Vector3>();
		var weldedUvs = new List<Vector2>();
		var weldedBoneIndex = new List<ushort>();
		var weldedBoneWeight = new List<float>();

		for ( var i = 0; i < positions.Count; i++ )
		{
			var p = positions[i];
			var key = ( (int) MathF.Round( p.x * 5000f ), (int) MathF.Round( p.y * 5000f ), (int) MathF.Round( p.z * 5000f ) );
			if ( !lookup.TryGetValue( key, out var index ) )
			{
				index = weldedPositions.Count;
				lookup[key] = index;
				weldedPositions.Add( p );
				weldedNormals.Add( i < normals.Count ? normals[i] : Vector3.Up );
				weldedUvs.Add( i < uvs.Count ? uvs[i] : Vector2.Zero );
				for ( var k = 0; k < 4; k++ )
				{
					weldedBoneIndex.Add( skinIndex[i * 4 + k] );
					weldedBoneWeight.Add( skinWeight[i * 4 + k] );
				}
			}
			remap[i] = index;
		}

		var triangles = new int[corners.Count];
		for ( var i = 0; i < corners.Count; i++ ) triangles[i] = remap[corners[i].P];

		// Edges.
		var edges = new HashSet<(int, int)>();
		for ( var t = 0; t + 2 < triangles.Length; t += 3 )
			for ( var e = 0; e < 3; e++ )
			{
				var i0 = triangles[t + e];
				var i1 = triangles[t + ( e + 1 ) % 3];
				if ( i0 == i1 ) continue;
				edges.Add( i0 < i1 ? ( i0, i1 ) : ( i1, i0 ) );
			}

		var points = weldedPositions.Count;
		var cloth = new SkinCloth
		{
			BindPositions = weldedPositions.ToArray(),
			Normals = weldedNormals.ToArray(),
			Uvs = weldedUvs.ToArray(),
			Triangles = triangles,
			BoneIndex = weldedBoneIndex.ToArray(),
			BoneWeight = weldedBoneWeight.ToArray(),
			BoneNames = names.ToArray(),
			BoneParents = parents.ToArray()
		};

		cloth.A = edges.Select( e => e.Item1 ).ToArray();
		cloth.B = edges.Select( e => e.Item2 ).ToArray();
		cloth.RestLength = new float[cloth.A.Length];
		for ( var i = 0; i < cloth.A.Length; i++ )
			cloth.RestLength[i] = ( cloth.BindPositions[cloth.A[i]] - cloth.BindPositions[cloth.B[i]] ).Length;

		// World bind pose.
		var localPos = localPositions.ToArray();
		var localRot = localRotations.ToArray();
		cloth.BindWorldPositions = new Vector3[names.Count];
		cloth.BindWorldRotations = new Rotation[names.Count];
		for ( var i = 0; i < names.Count; i++ )
		{
			var parent = parents[i];
			if ( parent < 0 || parent >= i )
			{
				cloth.BindWorldPositions[i] = localPos[i];
				cloth.BindWorldRotations[i] = localRot[i];
			}
			else
			{
				cloth.BindWorldPositions[i] = cloth.BindWorldPositions[parent] + cloth.BindWorldRotations[parent] * localPos[i];
				cloth.BindWorldRotations[i] = cloth.BindWorldRotations[parent] * localRot[i];
			}
		}

		// Pins: the highest band of the coat holds on to the body.
		var maxZ = cloth.BindPositions.Max( p => p.z );
		var minZ = cloth.BindPositions.Min( p => p.z );
		var threshold = maxZ - ( maxZ - minZ ) * pinTopFraction;
		cloth.Pinned = cloth.BindPositions.Select( p => p.z >= threshold ).ToArray();

		cloth.Positions = cloth.BindPositions.ToArray();
		cloth.Previous = cloth.BindPositions.ToArray();
		cloth.Targets = cloth.BindPositions.ToArray();

		// Mesh + model.
		var material = OwMaterials.Get( materialPath );
		var verts = cloth.Snapshot();
		var body = new BBox(
			new Vector3( cloth.BindPositions.Min( p => p.x ), cloth.BindPositions.Min( p => p.y ), cloth.BindPositions.Min( p => p.z ) ),
			new Vector3( cloth.BindPositions.Max( p => p.x ), cloth.BindPositions.Max( p => p.y ), cloth.BindPositions.Max( p => p.z ) ) );

		var mesh = new Mesh( material, MeshPrimitiveType.Triangles );
		mesh.CreateVertexBuffer( verts.Length, verts.AsSpan() );
		mesh.CreateIndexBuffer( cloth.Triangles.Length, cloth.Triangles.AsSpan() );
		mesh.AddSubMesh( material, 0, cloth.Triangles.Length, 0, verts.Length );
		mesh.Bounds = body;
		cloth.Mesh = mesh;

		var builder = Model.Builder.WithName( "ow_skin_cloth" );
		builder.WithViewBounds( body );
		builder.WithHullBounds( body );
		builder.AddMaterialGroup( "default" );
		builder.AddMesh( mesh );
		cloth.Model = builder.Create();

		return cloth;
	}

	/// <summary>Computes where the skeleton says every point should be.</summary>
	public void UpdateTargets( Rotation[] boneRotations )
	{
		for ( var i = 0; i < Targets.Length; i++ )
		{
			var position = Vector3.Zero;
			for ( var k = 0; k < 4; k++ )
			{
				var weight = BoneWeight[i * 4 + k];
				if ( weight <= 0f ) continue;
				var bone = BoneIndex[i * 4 + k];
				var rot = bone < boneRotations.Length ? boneRotations[bone] : Rotation.Identity;
				var pivot = BindWorldPositions[bone];
				position += ( pivot + rot * ( BindPositions[i] - pivot ) ) * weight;
			}

			Targets[i] = position;
		}
	}

	/// <summary>Verlet step: gravity, wind, edge constraints, then a pull back towards the skeleton.</summary>
	public void Step( float dt, int iterations = 4, float gravity = -9.8f, Vector3? wind = null, float anchorStrength = 0.25f, float damping = 0.02f )
	{
		var gravityStep = new Vector3( 0f, 0f, gravity ) * ( dt * dt );
		var windStep = ( wind ?? Vector3.Zero ) * ( dt * dt );

		for ( var i = 0; i < Positions.Length; i++ )
		{
			if ( Pinned[i] ) { Positions[i] = Targets[i]; continue; }

			var current = Positions[i];
			var velocity = ( current - Previous[i] ) * ( 1f - damping );
			var next = current + velocity + gravityStep + windStep;
			Previous[i] = current;
			Positions[i] = next;
		}

		for ( var pass = 0; pass < iterations; pass++ )
		{
			for ( var i = 0; i < A.Length; i++ )
			{
				var i0 = A[i];
				var i1 = B[i];
				var delta = Positions[i1] - Positions[i0];
				var length = delta.Length;
				if ( length < 1e-6f ) continue;

				var move = delta * ( 0.5f * ( length - RestLength[i] ) / length );
				if ( !Pinned[i0] ) Positions[i0] += move;
				if ( !Pinned[i1] ) Positions[i1] -= move;
			}

			// Pull towards the skinned position: this is what keeps the coat on the body.
			for ( var i = 0; i < Positions.Length; i++ )
			{
				if ( Pinned[i] ) continue;
				Positions[i] += ( Targets[i] - Positions[i] ) * anchorStrength;
			}
		}
	}

	Vertex[] Snapshot()
	{
		var verts = new Vertex[Positions.Length];
		for ( var i = 0; i < Positions.Length; i++ )
		{
			verts[i] = new Vertex
			{
				Position = Positions[i],
				Normal = Normals[i],
				Tangent = new Vector4( 1f, 0f, 0f, 1f ),
				Color = Color.White,
				TexCoord0 = new Vector4( Uvs[i].x, Uvs[i].y, 0f, 0f ),
				TexCoord1 = Vector4.Zero
			};
		}
		return verts;
	}

	public BBox Upload()
	{
		var verts = Snapshot();
		Mesh.SetVertexBufferData( verts.AsSpan() );

		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var v in verts ) { min = Vector3.Min( min, v.Position ); max = Vector3.Max( max, v.Position ); }
		var bounds = new BBox( min, max );
		Mesh.Bounds = bounds;
		return bounds;
	}

	/// <summary>Twist that increases with height, matching OwSkinned.Twist so body and coat agree.</summary>
	public Rotation[] Twist( float degrees, float baseHeight = 0.9f, float topHeight = 1.85f )
	{
		var rotations = new Rotation[BoneCount];
		for ( var i = 0; i < BoneCount; i++ )
		{
			var t = Math.Clamp( ( BindWorldPositions[i].z - baseHeight ) / MathF.Max( 0.01f, topHeight - baseHeight ), 0f, 1f );
			rotations[i] = Rotation.FromAxis( Vector3.Up, degrees * t );
		}
		return rotations;
	}

	static float F( string s ) => float.Parse( s, System.Globalization.CultureInfo.InvariantCulture );
}




