using System;
using System.Collections.Generic;
using System.Linq;

namespace OwMount;

/// <summary>
/// A baked Overwatch animation clip: one local transform per bone per frame, produced by
/// `OwObj anim &lt;clip.owanimclip&gt; &lt;out.anim.bin&gt;`.
///
/// Playing it means composing the local transforms down the model's bone hierarchy and then handing
/// the world transforms to <see cref="OwSkinned.ApplyWorld"/> 鈥?we skin on the CPU because the engine's
/// skinning pass ignores meshes built at runtime (see SKINNING-NOTES.md).
/// </summary>
public sealed class OwAnim
{
	public string[] BoneNames;
	public int FrameCount;
	public float Fps;

	// frames * bones, flattened.
	public Vector3[] Positions;
	public Rotation[] Rotations;
	public Vector3[] Scales;

	Dictionary<string, int> byName;

	public static OwAnim Read( string path )
	{
		var bytes = OwContent.ReadBytes( path ).ToArray();
		if ( bytes.Length < 20 ) throw new Exception( "anim file too short" );

		var magic = System.Text.Encoding.ASCII.GetString( bytes, 0, 8 );
		if ( magic != "OWANIM01" ) throw new Exception( "bad anim magic: " + magic );

		var offset = 8;
		var boneCount = (int) BitConverter.ToUInt32( bytes, offset ); offset += 4;
		var frameCount = (int) BitConverter.ToUInt32( bytes, offset ); offset += 4;
		var fps = BitConverter.ToSingle( bytes, offset ); offset += 4;

		var names = new string[boneCount];
		for ( var i = 0; i < boneCount; i++ )
		{
			var length = BitConverter.ToUInt16( bytes, offset ); offset += 2;
			names[i] = System.Text.Encoding.UTF8.GetString( bytes, offset, length ); offset += length;
		}

		var anim = new OwAnim
		{
			BoneNames = names,
			FrameCount = frameCount,
			Fps = fps,
			Positions = new Vector3[frameCount * boneCount],
			Rotations = new Rotation[frameCount * boneCount],
			Scales = new Vector3[frameCount * boneCount]
		};

		for ( var f = 0; f < frameCount; f++ )
		{
			for ( var b = 0; b < boneCount; b++ )
			{
				var index = f * boneCount + b;
				var px = BitConverter.ToSingle( bytes, offset ); offset += 4;
				var py = BitConverter.ToSingle( bytes, offset ); offset += 4;
				var pz = BitConverter.ToSingle( bytes, offset ); offset += 4;
				var qx = BitConverter.ToSingle( bytes, offset ); offset += 4;
				var qy = BitConverter.ToSingle( bytes, offset ); offset += 4;
				var qz = BitConverter.ToSingle( bytes, offset ); offset += 4;
				var qw = BitConverter.ToSingle( bytes, offset ); offset += 4;
				var sx = BitConverter.ToSingle( bytes, offset ); offset += 4;
				var sy = BitConverter.ToSingle( bytes, offset ); offset += 4;
				var sz = BitConverter.ToSingle( bytes, offset ); offset += 4;

				anim.Positions[index] = new Vector3( px, py, pz );
				anim.Rotations[index] = new Rotation( qx, qy, qz, qw );
				anim.Scales[index] = new Vector3( sx, sy, sz );
			}
		}

		anim.byName = new Dictionary<string, int>( boneCount );
		for ( var i = 0; i < boneCount; i++ ) anim.byName[names[i]] = i;

		return anim;
	}

	public bool HasBone( string name ) => byName?.ContainsKey( name ) ?? false;

	/// <summary>World transforms for the model's bones at the given frame (seconds * fps).</summary>
	public Transform[] ComposeWorld( OwSkinned rig, float seconds )
	{
		// The exporter writes absolute transforms in the animation rig's space (Y up), while the model
		// skeleton is Z up, so each animated bone is rotated by +90 about X. Bones the clip does not
		// mention stay at their bind world transform.
		var axisFix = Rotation.From( new Angles( 90f, 0f, 0f ) );

		var frame = Math.Clamp( (int) MathF.Round( seconds * Fps ), 0, FrameCount - 1 );
		var count = rig.BoneCount;
		var world = new Transform[count];
		var animated = 0;

		for ( var i = 0; i < count; i++ )
		{
			var name = rig.BoneNames[i];

			if ( byName is not null && byName.TryGetValue( name, out var animBone ) )
			{
				var index = frame * BoneNames.Length + animBone;
				var position = axisFix * Positions[index];
				var rotation = axisFix * Rotations[index] * axisFix.Inverse;
				world[i] = new Transform( position, rotation, Scales[index] );
				animated++;
			}
			else
			{
				world[i] = new Transform( rig.BindWorldPositions[i], rig.BindWorldRotations[i], Vector3.One );
			}
		}

		LastAnimatedBones = animated;
		return world;
	}

	/// <summary>How many of the model's bones the last <see cref="ComposeWorld"/> call actually animated.</summary>
	public int LastAnimatedBones { get; private set; }

	/// <summary>Convenience: pose the rig at a time in seconds and upload the skinned mesh.</summary>
	public BBox Play( OwSkinned rig, float seconds ) => rig.ApplyWorld( ComposeWorld( rig, seconds ) );
}

