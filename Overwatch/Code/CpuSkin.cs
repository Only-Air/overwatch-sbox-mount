using System;
using System.Collections.Generic;
using System.Linq;

namespace OwMount;

/// <summary>
/// CPU side skinning. The engine's own skinning pass does not pick up blend attributes on meshes we
/// build at runtime (see SKINNING-NOTES.md), but a mesh can be rewritten after the fact with
/// SetVertexBufferData, so we can deform it ourselves: every vertex is blended between the bind
/// positions of the bones it is weighted to, exactly like a vertex shader would.
///
/// This is also the foundation for cloth: a solver moves the bones, this turns the bone motion into
/// vertex motion, and the renderer just draws the buffer we uploaded.
/// </summary>
public static class CpuSkin
{
	/// <summary>One bone: where it sits in the bind pose and where the current pose puts it.</summary>
	public struct BonePose
	{
		public Vector3 BindPosition;
		public Vector3 PosePosition;
		public Rotation PoseRotation;

		public Vector3 Apply( Vector3 vertex ) => PosePosition + PoseRotation * ( vertex - BindPosition );
	}

	/// <summary>A vertex with up to four bone weights, kept on the CPU side.</summary>
	public struct WeightedVertex
	{
		public Vector3 Position;
		public Vector3 Normal;
		public Vector2 Uv;
		public int B0, B1, B2, B3;
		public float W0, W1, W2, W3;
	}

	/// <summary>Blends one vertex between its bones.</summary>
	public static Vector3 Skin( WeightedVertex vertex, BonePose[] bones )
	{
		var result = Vector3.Zero;
		result += bones[vertex.B0].Apply( vertex.Position ) * vertex.W0;
		if ( vertex.W1 > 0f ) result += bones[vertex.B1].Apply( vertex.Position ) * vertex.W1;
		if ( vertex.W2 > 0f ) result += bones[vertex.B2].Apply( vertex.Position ) * vertex.W2;
		if ( vertex.W3 > 0f ) result += bones[vertex.B3].Apply( vertex.Position ) * vertex.W3;
		return result;
	}

	/// <summary>Skinned vertices as renderer-ready s&amp;box vertices.</summary>
	public static Vertex[] ToVertices( IReadOnlyList<WeightedVertex> source, BonePose[] bones )
	{
		var verts = new Vertex[source.Count];
		for ( var i = 0; i < source.Count; i++ )
		{
			var v = source[i];
			var skinned = Skin( v, bones );
			var skinnedNormal = ( bones[v.B0].PoseRotation * v.Normal ) * v.W0;
			if ( v.W1 > 0f ) skinnedNormal += ( bones[v.B1].PoseRotation * v.Normal ) * v.W1;
			verts[i] = new Vertex
			{
				Position = skinned,
				Normal = skinnedNormal.Normal,
				Tangent = new Vector4( 1f, 0f, 0f, 1f ),
				Color = Color.White,
				TexCoord0 = new Vector4( v.Uv.x, v.Uv.y, 0f, 0f ),
				TexCoord1 = Vector4.Zero
			};
		}
		return verts;
	}

	/// <summary>Pushes skinned vertices into a live mesh and refits its bounds.</summary>
	public static BBox Upload( Mesh mesh, Vertex[] verts )
	{
		mesh.SetVertexBufferData( verts.AsSpan() );

		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var v in verts )
		{
			min = Vector3.Min( min, v.Position );
			max = Vector3.Max( max, v.Position );
		}

		var bounds = new BBox( min, max );
		mesh.Bounds = bounds;
		return bounds;
	}
}

/// <summary>A two bone strip whose top half is skinned by the CPU, for proving the pipeline.</summary>
public static class CpuSkinLab
{
	public const float Bottom = 0.9f;
	public const float Joint = 1.3f;
	public const float Top = 1.7f;

	/// <summary>Weighted strap: everything below the joint rides bone 0, everything above rides bone 1.</summary>
	public static List<CpuSkin.WeightedVertex> BuildWeighted( out List<int> indices )
	{
		var verts = new List<CpuSkin.WeightedVertex>();
		var tris = new List<int>();

		void Quad( float z0, float z1, float w1AtZ0, float w1AtZ1 )
		{
			var i0 = verts.Count;
			var corners = new[]
			{
				( new Vector3( -0.2f, -0.02f, z0 ), new Vector2( 0f, 0f ), w1AtZ0 ),
				( new Vector3( 0.2f, -0.02f, z0 ), new Vector2( 1f, 0f ), w1AtZ0 ),
				( new Vector3( 0.2f, -0.02f, z1 ), new Vector2( 1f, 1f ), w1AtZ1 ),
				( new Vector3( -0.2f, -0.02f, z1 ), new Vector2( 0f, 1f ), w1AtZ1 ),
			};

			foreach ( var (position, uv, w1) in corners )
			{
				verts.Add( new CpuSkin.WeightedVertex
				{
					Position = position,
					Normal = new Vector3( 0f, -1f, 0f ),
					Uv = uv,
					B0 = 0,
					B1 = 1,
					W0 = 1f - w1,
					W1 = w1
				} );
			}

			tris.AddRange( new[] { i0, i0 + 1, i0 + 2, i0, i0 + 2, i0 + 3 } );
		}

		Quad( Bottom, Joint, 0f, 0f );
		Quad( Joint, Top, 0f, 1f );
		indices = tris;
		return verts;
	}

	/// <summary>Bone poses: root unmoved, tip rotated about the joint by <paramref name="tipYaw"/> degrees.</summary>
	public static CpuSkin.BonePose[] Poses( float tipYaw ) => new[]
	{
		new CpuSkin.BonePose { BindPosition = new Vector3( 0f, 0f, Bottom ), PosePosition = new Vector3( 0f, 0f, Bottom ), PoseRotation = Rotation.Identity },
		new CpuSkin.BonePose { BindPosition = new Vector3( 0f, 0f, Joint ), PosePosition = new Vector3( 0f, 0f, Joint ), PoseRotation = Rotation.From( new Angles( 0f, tipYaw, 0f ) ) }
	};

	/// <summary>Builds the strap already bent by <paramref name="tipYaw"/> degrees, plus its mesh.</summary>
	public static Model Build( float tipYaw, out Mesh outMesh, out Vertex[] outVerts )
	{
		var weighted = BuildWeighted( out var indices );
		var bones = Poses( tipYaw );
		var verts = CpuSkin.ToVertices( weighted, bones );

		var material = OwMaterials.Get( "materials/ow/body.vmat" );
		var mesh = new Mesh( material, MeshPrimitiveType.Triangles );
		mesh.CreateVertexBuffer( verts.Length, verts.AsSpan() );
		mesh.CreateIndexBuffer( indices.Count, indices.ToArray().AsSpan() );
		mesh.AddSubMesh( material, 0, indices.Count, 0, verts.Length );

		var min = new Vector3( float.MaxValue );
		var max = new Vector3( float.MinValue );
		foreach ( var v in verts ) { min = Vector3.Min( min, v.Position ); max = Vector3.Max( max, v.Position ); }
		var bounds = new BBox( min, max );
		mesh.Bounds = bounds;

		var builder = Model.Builder.WithName( "ow_cpu_skin" );
		builder.WithViewBounds( bounds );
		builder.WithHullBounds( bounds );
		builder.AddBone( "root", new Vector3( 0f, 0f, Bottom ), Rotation.Identity, null );
		builder.AddBone( "tip", new Vector3( 0f, 0f, Joint ), Rotation.Identity, "root" );
		builder.AddMaterialGroup( "default" );
		builder.AddMesh( mesh );

		outMesh = mesh;
		outVerts = verts;
		return builder.Create();
	}
}

