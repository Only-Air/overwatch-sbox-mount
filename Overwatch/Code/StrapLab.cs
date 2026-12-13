using System;
using System.Collections.Generic;
using System.Linq;

namespace OwMount;

/// <summary>
/// Modern s&amp;box vertex layout: attributes on the fields, no explicit layout array. Variant A packs
/// bone indices and weights as four bytes each and is the one the engine reads correctly. Variant B
/// (float4 weights) is kept only as a record of the stride mismatch it causes.
/// </summary>
public struct SkinVertexA
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.Color] public Color32 Color;
	[VertexLayout.TexCoord( 0 )] public Vector4 TexCoord0;
	[VertexLayout.TexCoord( 1 )] public Vector4 TexCoord1;
	[VertexLayout.BlendIndices( 0 )] public Color32 BlendIndices;
	[VertexLayout.BlendWeight( 0 )] public Color32 BlendWeight;
}

/// <summary>Variant B: byte indices, float weights. Breaks the stride, kept for the write-up.</summary>
public struct SkinVertexB
{
	[VertexLayout.Position] public Vector3 Position;
	[VertexLayout.Normal] public Vector3 Normal;
	[VertexLayout.Tangent] public Vector4 Tangent;
	[VertexLayout.Color] public Color32 Color;
	[VertexLayout.TexCoord( 0 )] public Vector4 TexCoord0;
	[VertexLayout.TexCoord( 1 )] public Vector4 TexCoord1;
	[VertexLayout.BlendIndices( 0 )] public Color32 BlendIndices;
	[VertexLayout.BlendWeight( 0 )] public Vector4 BlendWeight;
}

/// <summary>Keeps a bone at a fixed angle, for poking at the skeleton outside an animation graph.</summary>
public class BonePoser : Component
{
	public string Bone = "tip";
	public float Angle = 45f;

	protected override void OnUpdate()
	{
		var renderer = Components.Get<SkinnedModelRenderer>();
		if ( renderer is null || !renderer.Model.IsValid() ) return;
		var bone = renderer.Model.Bones.GetBone( Bone );
		if ( bone is null ) return;

		var current = renderer.GetBoneTransforms( true )[bone.Index];
		var extra = Rotation.From( new Angles( 0f, Angle, 0f ) );
		renderer.SetBoneTransform( bone, new Transform( current.Position, current.Rotation * extra, current.Scale ) );
	}
}

/// <summary>
/// A two bone vertical strip used to prove that a runtime mesh + runtime skeleton + runtime clip
/// actually deform. Bottom half rides "root", top half rides "tip", so a tip rotation bends the strip.
/// </summary>
public static class StrapLab
{
	const float Bottom = 0.9f;
	const float Middle = 1.3f;
	const float Top = 1.7f;

	/// <summary>Adds a quad whose bottom and top edges are weighted to bone 1 ("tip") by the given amounts.</summary>
	static void AddQuad( List<SkinVertexA> verts, List<int> indices, float z0, float z1, float tipAtZ0, float tipAtZ1, float x )
	{
		var i0 = verts.Count;
		var corners = new[]
		{
			( new Vector3( -0.2f, -0.02f, z0 ), new Vector2( 0f, 0f ), tipAtZ0 ),
			( new Vector3( 0.2f, -0.02f, z0 ), new Vector2( 1f, 0f ), tipAtZ0 ),
			( new Vector3( 0.2f, -0.02f, z1 ), new Vector2( 1f, 1f ), tipAtZ1 ),
			( new Vector3( -0.2f, -0.02f, z1 ), new Vector2( 0f, 1f ), tipAtZ1 ),
		};

		foreach ( var (p, uv, tipWeight ) in corners )
		{
			verts.Add( new SkinVertexA
			{
				Position = new Vector3( p.x + x, p.y, p.z ),
				Normal = new Vector3( 0f, -1f, 0f ),
				Tangent = new Vector4( 1f, 0f, 0f, 1f ),
				Color = Color32.White,
				TexCoord0 = new Vector4( uv.x, uv.y, 0f, 0f ),
				TexCoord1 = Vector4.Zero,
				BlendIndices = new Color32( 0, 1, 0, 0 ),
				BlendWeight = new Color32(
					(byte) MathF.Round( ( 1f - tipWeight ) * 255f ),   // bone 0 = root
					(byte) MathF.Round( tipWeight * 255f ),             // bone 1 = tip
					0, 0 )
			} );
		}

		indices.AddRange( new[] { i0, i0 + 1, i0 + 2, i0, i0 + 2, i0 + 3 } );
	}

	/// <summary>Bottom half rigid to root, top half rigid to tip.</summary>
	public static Model BuildA( float x = 0f )
	{
		var verts = new List<SkinVertexA>();
		var indices = new List<int>();
		AddQuad( verts, indices, Bottom, Middle, 0f, 0f, x );
		AddQuad( verts, indices, Middle, Top, 1f, 1f, x );
		return Create( verts, indices, x, "ow_strap_a" );
	}

	/// <summary>Smooth blend across the middle edge, to show interpolation rather than a hard bend.</summary>
	public static Model BuildSmooth( float x = 0f )
	{
		var verts = new List<SkinVertexA>();
		var indices = new List<int>();
		AddQuad( verts, indices, Bottom, Middle, 0f, 1f, x );
		AddQuad( verts, indices, Middle, Top, 0f, 1f, x );
		return Create( verts, indices, x, "ow_strap_smooth" );
	}

	public static Model BuildB( float x = 0f )
	{
		var verts = new List<SkinVertexB>();
		var indices = new List<int>();
		// Variant B only exists to show the stride break, geometry correctness is not the point.
		void Quad( float z0, float z1 )
		{
			var i0 = verts.Count;
			foreach ( var (p, uv) in new[]
			{
				( new Vector3( -0.2f, -0.02f, z0 ), new Vector2( 0f, 0f ) ),
				( new Vector3( 0.2f, -0.02f, z0 ), new Vector2( 1f, 0f ) ),
				( new Vector3( 0.2f, -0.02f, z1 ), new Vector2( 1f, 1f ) ),
				( new Vector3( -0.2f, -0.02f, z1 ), new Vector2( 0f, 1f ) ),
			} )
			{
				verts.Add( new SkinVertexB
				{
					Position = new Vector3( p.x + x, p.y, p.z ),
					Normal = new Vector3( 0f, -1f, 0f ),
					Tangent = new Vector4( 1f, 0f, 0f, 1f ),
					Color = Color32.White,
					TexCoord0 = new Vector4( uv.x, uv.y, 0f, 0f ),
					TexCoord1 = Vector4.Zero,
					BlendIndices = new Color32( 0, 1, 0, 0 ),
					BlendWeight = new Vector4( 1f, 0f, 0f, 0f )
				} );
			}
			indices.AddRange( new[] { i0, i0 + 1, i0 + 2, i0, i0 + 2, i0 + 3 } );
		}
		Quad( Bottom, Middle );
		Quad( Middle, Top );
		return CreateB( verts, indices, x );
	}

	static Model Create( List<SkinVertexA> verts, List<int> indices, float x, string name )
	{
		var bounds = new BBox( new Vector3( x - 0.25f, -0.05f, Bottom - 0.05f ), new Vector3( x + 0.25f, 0.05f, Top + 0.05f ) );
		var material = OwMaterials.Get( "materials/ow/body.vmat" );

		var mesh = new Mesh( material, MeshPrimitiveType.Triangles );
		mesh.CreateVertexBuffer( verts.Count, verts.ToArray().AsSpan() );
		mesh.CreateIndexBuffer( indices.Count, indices.ToArray().AsSpan() );
		mesh.AddSubMesh( material, 0, indices.Count, 0, verts.Count );
		mesh.Bounds = bounds;

		return Build( mesh, bounds, x, name );
	}

	static Model CreateB( List<SkinVertexB> verts, List<int> indices, float x )
	{
		var bounds = new BBox( new Vector3( x - 0.25f, -0.05f, Bottom - 0.05f ), new Vector3( x + 0.25f, 0.05f, Top + 0.05f ) );
		var material = OwMaterials.Get( "materials/ow/body.vmat" );

		var mesh = new Mesh( material, MeshPrimitiveType.Triangles );
		mesh.CreateVertexBuffer( verts.Count, verts.ToArray().AsSpan() );
		mesh.CreateIndexBuffer( indices.Count, indices.ToArray().AsSpan() );
		mesh.AddSubMesh( material, 0, indices.Count, 0, verts.Count );
		mesh.Bounds = bounds;

		return Build( mesh, bounds, x, "ow_strap_b" );
	}

	static Model Build( Mesh mesh, BBox bounds, float x, string name )
	{
		var builder = Model.Builder.WithName( name );
		builder.WithViewBounds( bounds );
		builder.WithHullBounds( bounds );
		builder.AddBone( "root", new Vector3( x, 0f, Bottom ), Rotation.Identity, null );
		builder.AddBone( "tip", new Vector3( x, 0f, Top ), Rotation.Identity, "root" );
		builder.AddMaterialGroup( "default" );
		builder.AddMesh( mesh );
		return builder.Create();
	}

	/// <summary>Bones of the strap, as (name, model position, parent) - shared with the skeleton builder.</summary>
	public static (string Name, Vector3 Position, string Parent)[] Bones( float x = 0f ) => new[]
	{
		( "root", new Vector3( x, 0f, Bottom ), (string) null ),
		( "tip", new Vector3( x, 0f, Top ), "root" )
	};
}
