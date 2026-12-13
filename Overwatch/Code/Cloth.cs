using System;
using System.Collections.Generic;
using System.Linq;

namespace OwMount;

/// <summary>
/// A position based cloth: verlet points, distance constraints from the mesh edges, a pinned band at
/// the top, and a vertex buffer we push back into the mesh every step. It runs on the CPU because the
/// engine's own skinning/cloth passes don't see meshes we build at runtime; rewriting the buffer with
/// SetVertexBufferData does work (see SKINNING-NOTES.md).
/// </summary>
public sealed class Cloth
{
	public Mesh Mesh;
	public Vector3[] Positions;
	public Vector3[] Previous;
	public Vector3[] Normals;
	public Vector2[] Uvs;
	public bool[] Pinned;
	public int[] IndexA;
	public int[] IndexB;
	public float[] RestLength;
	public Material Material;

	Vertex[] buffer;

	public int PointCount => Positions?.Length ?? 0;
	public int ConstraintCount => IndexA?.Length ?? 0;
	public int PinnedCount => Pinned?.Count( p => p ) ?? 0;

	/// <summary>Builds a cloth out of an OBJ that sits in this addon's assets.</summary>
	public static Cloth FromObj( string objPath, string materialPath, float pinTopFraction = 0.08f, int pinAxis = 2 )
	{
		if ( !OwContent.Exists( objPath ) ) throw new Exception( $"missing mounted file {objPath}" );

		var positions = new List<Vector3>();
		var normals = new List<Vector3>();
		var uvs = new List<Vector2>();
		var tris = new List<int>();

		foreach ( var raw in OwContent.ReadText( objPath ).Split( '\n' ) )
		{
			var line = raw.TrimEnd( '\r' );
			if ( line.Length < 2 ) continue;

			if ( line.StartsWith( "v " ) )
			{
				var p = line.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
				// The converter writes (Y, Z, X) for the s&box importer; a runtime mesh remaps itself.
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
					for ( var k = 0; k < 3; k++ )
						tris.Add( int.Parse( p[i + k].Split( '/' )[0] ) - 1 );
			}
		}

		if ( positions.Count == 0 || tris.Count < 3 ) throw new Exception( $"{objPath}: no geometry" );

		// OBJ geometry comes in with a vertex per corner in places, which would leave the cloth in
		// disconnected islands. Weld vertices that share a position so the constraints connect up.
		var lookup = new Dictionary<(int, int, int), int>();
		var remap = new int[positions.Count];
		var weldedPositions = new List<Vector3>();
		var weldedNormals = new List<Vector3>();
		var weldedUvs = new List<Vector2>();
		for ( var i = 0; i < positions.Count; i++ )
		{
			var p = positions[i];
			var key = ( (int) MathF.Round( p.x * 10000f ), (int) MathF.Round( p.y * 10000f ), (int) MathF.Round( p.z * 10000f ) );
			if ( !lookup.TryGetValue( key, out var index ) )
			{
				index = weldedPositions.Count;
				lookup[key] = index;
				weldedPositions.Add( p );
				weldedNormals.Add( i < normals.Count ? normals[i] : Vector3.Up );
				weldedUvs.Add( i < uvs.Count ? uvs[i] : Vector2.Zero );
			}
			remap[i] = index;
		}

		for ( var i = 0; i < tris.Count; i++ ) tris[i] = remap[tris[i]];
		positions = weldedPositions;
		normals = weldedNormals;
		uvs = weldedUvs;

		var cloth = new Cloth
		{
			Positions = positions.ToArray(),
			Previous = positions.ToArray(),
			Normals = normals.Count == positions.Count ? normals.ToArray() : Enumerable.Repeat( Vector3.Up, positions.Count ).ToArray(),
			Uvs = uvs.Count == positions.Count ? uvs.ToArray() : new Vector2[positions.Count],
			Material = OwMaterials.Get( materialPath )
		};

		// Pins: the highest band along the given axis holds on to the body, everything else hangs.
		float Axis( Vector3 p ) => pinAxis == 0 ? p.x : pinAxis == 1 ? p.y : p.z;
		var maxZ = cloth.Positions.Max( Axis );
		var minZ = cloth.Positions.Min( Axis );
		var threshold = maxZ - ( maxZ - minZ ) * pinTopFraction;
		cloth.Pinned = cloth.Positions.Select( p => Axis( p ) >= threshold ).ToArray();

		// One constraint per unique edge.
		var edges = new HashSet<(int, int)>();
		var a = new List<int>();
		var b = new List<int>();
		for ( var t = 0; t + 2 < tris.Count; t += 3 )
		{
			for ( var e = 0; e < 3; e++ )
			{
				var i0 = tris[t + e];
				var i1 = tris[t + ( e + 1 ) % 3];
				if ( i0 == i1 ) continue;
				var key = i0 < i1 ? ( i0, i1 ) : ( i1, i0 );
				if ( !edges.Add( key ) ) continue;
				a.Add( key.Item1 );
				b.Add( key.Item2 );
			}
		}

		cloth.IndexA = a.ToArray();
		cloth.IndexB = b.ToArray();
		cloth.RestLength = new float[cloth.IndexA.Length];
		for ( var i = 0; i < cloth.IndexA.Length; i++ )
			cloth.RestLength[i] = ( cloth.Positions[cloth.IndexA[i]] - cloth.Positions[cloth.IndexB[i]] ).Length;

		// Index buffer and mesh.
		var mesh = new Mesh( cloth.Material, MeshPrimitiveType.Triangles );
		cloth.buffer = cloth.Snapshot();
		mesh.CreateVertexBuffer( cloth.buffer.Length, cloth.buffer.AsSpan() );
		mesh.CreateIndexBuffer( tris.Count, tris.ToArray().AsSpan() );
		mesh.AddSubMesh( cloth.Material, 0, tris.Count, 0, cloth.buffer.Length );
		mesh.Bounds = cloth.Bounds();
		cloth.Mesh = mesh;

		return cloth;
	}

	/// <summary>Pushes the current point positions into the upload buffer and then into the mesh.</summary>
	public BBox Upload()
	{
		mesh_Dirty();
		return Bounds();
	}

	void mesh_Dirty()
	{
		for ( var i = 0; i < buffer.Length; i++ )
			buffer[i].Position = Positions[i];

		Mesh.SetVertexBufferData( buffer.AsSpan() );
		Mesh.Bounds = Bounds();
	}

	public BBox Bounds()
	{
		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var p in Positions ) { min = Vector3.Min( min, p ); max = Vector3.Max( max, p ); }
		return new BBox( min, max );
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

	/// <summary>One verlet step with <paramref name="iterations"/> constraint relaxation passes.</summary>
	public void Step( float dt, int iterations = 3, float gravity = -9.8f, Vector3? wind = null, float damping = 0.01f )
	{
		var gravityStep = new Vector3( 0f, 0f, gravity ) * ( dt * dt );
		var windStep = ( wind ?? Vector3.Zero ) * ( dt * dt );

		for ( var i = 0; i < Positions.Length; i++ )
		{
			if ( Pinned[i] ) continue;

			var current = Positions[i];
			var velocity = ( current - Previous[i] ) * ( 1f - damping );
			var next = current + velocity + gravityStep + windStep;
			Previous[i] = current;
			Positions[i] = next;
		}

		for ( var pass = 0; pass < iterations; pass++ )
		{
			for ( var i = 0; i < IndexA.Length; i++ )
			{
				var i0 = IndexA[i];
				var i1 = IndexB[i];
				var p0 = Positions[i0];
				var p1 = Positions[i1];
				var delta = p1 - p0;
				var length = delta.Length;
				if ( length < 1e-6f ) continue;

				var difference = ( length - RestLength[i] ) / length;
				var move = delta * ( 0.5f * difference );

				if ( !Pinned[i0] ) Positions[i0] = p0 + move;
				if ( !Pinned[i1] ) Positions[i1] = p1 - move;
			}
		}
	}

	static float Parse( string s ) => float.Parse( s, System.Globalization.CultureInfo.InvariantCulture );

	/// <summary>
	/// A flat curtain pinned along its top edge. Deterministic and fast, which makes it a good test bed
	/// for the solver: gravity straight down, wind sideways.
	/// </summary>
	public static Cloth Sheet( int columns = 16, int rows = 24, float width = 1.2f, float height = 1.6f, string materialPath = "materials/ow/coat.vmat" )
	{
		var positions = new List<Vector3>();
		var normals = new List<Vector3>();
		var uvs = new List<Vector2>();
		var tris = new List<int>();

		for ( var y = 0; y <= rows; y++ )
		{
			for ( var x = 0; x <= columns; x++ )
			{
				var u = x / (float) columns;
				var v = y / (float) rows;
				positions.Add( new Vector3( ( u - 0.5f ) * width, 0f, height - v * height ) );
				normals.Add( new Vector3( 0f, -1f, 0f ) );
				uvs.Add( new Vector2( u, v ) );
			}
		}

		for ( var y = 0; y < rows; y++ )
		{
			for ( var x = 0; x < columns; x++ )
			{
				var i0 = y * ( columns + 1 ) + x;
				var i1 = i0 + 1;
				var i2 = i0 + columns + 2;
				var i3 = i0 + columns + 1;
				// Clockwise when seen from -Y, which is the side the normals face and the side we look from.
				tris.AddRange( new[] { i0, i2, i1, i0, i3, i2 } );
			}
		}

		var cloth = new Cloth
		{
			Positions = positions.ToArray(),
			Previous = positions.ToArray(),
			Normals = normals.ToArray(),
			Uvs = uvs.ToArray(),
			Pinned = positions.Select( ( p, i ) => i < columns + 1 ).ToArray(),
			Material = OwMaterials.Get( materialPath )
		};

		var a = new List<int>();
		var b = new List<int>();
		var edges = new HashSet<(int, int)>();
		for ( var t = 0; t + 2 < tris.Count; t += 3 )
		{
			for ( var e = 0; e < 3; e++ )
			{
				var i0 = tris[t + e];
				var i1 = tris[t + ( e + 1 ) % 3];
				var key = i0 < i1 ? ( i0, i1 ) : ( i1, i0 );
				if ( !edges.Add( key ) ) continue;
				a.Add( key.Item1 );
				b.Add( key.Item2 );
			}
		}

		cloth.IndexA = a.ToArray();
		cloth.IndexB = b.ToArray();
		cloth.RestLength = new float[cloth.IndexA.Length];
		for ( var i = 0; i < cloth.IndexA.Length; i++ )
			cloth.RestLength[i] = ( cloth.Positions[cloth.IndexA[i]] - cloth.Positions[cloth.IndexB[i]] ).Length;

		var mesh = new Mesh( cloth.Material, MeshPrimitiveType.Triangles );
		cloth.buffer = cloth.Snapshot();
		mesh.CreateVertexBuffer( cloth.buffer.Length, cloth.buffer.AsSpan() );
		mesh.CreateIndexBuffer( tris.Count, tris.ToArray().AsSpan() );
		mesh.AddSubMesh( cloth.Material, 0, tris.Count, 0, cloth.buffer.Length );
		mesh.Bounds = cloth.Bounds();
		cloth.Mesh = mesh;
		return cloth;
	}
}



