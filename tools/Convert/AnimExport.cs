using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

/// <summary>
/// Reads a .owanimclip (the OWLib export format, owm-formats/owanimclip.txt) and writes a flat binary
/// the s&box side can play: one local transform per bone per frame, already interpolated.
///
///   "OWANIM01" | u32 boneCount | u32 frameCount | f32 fps
///   per bone: u16 nameLength | name (UTF-8)
///   frames: frameCount * boneCount * (3f position, 4f quaternion, 3f scale)
/// </summary>
internal static class AnimExport
{
    sealed class Track
    {
        public int Type;              // 0 position, 1 rotation, 2 scale
        public int ComponentCount;
        public List<int> Frames = new();
        public List<float[]> Values = new();
    }

    sealed class Bone
    {
        public string Name;
        public readonly List<Track> Tracks = new();
    }

    public static int Run( string clipPath, string outPath )
    {
        using var stream = File.OpenRead( clipPath );
        using var reader = new BinaryReader( stream );

        var major = reader.ReadUInt16();
        var minor = reader.ReadUInt16();
        var boneCount = reader.ReadInt32();
        var fps = reader.ReadSingle();   // the exporter writes a float here, not the u32 the spec says
        var duration = reader.ReadUInt32();

        Console.WriteLine( $"{Path.GetFileName( clipPath )}: v{major}.{minor} bones={boneCount} fps={fps} duration={duration}" );

        var bones = new List<Bone>( boneCount );
        var maxFrame = 0;
        for ( var b = 0; b < boneCount; b++ )
        {
            var bone = new Bone { Name = ReadString( reader ) };
            var trackCount = reader.ReadInt32();
            for ( var t = 0; t < trackCount; t++ )
            {
                var track = new Track
                {
                    Type = reader.ReadInt32(),
                    ComponentCount = 0,
                };
                var keyframeCount = reader.ReadInt32();
                track.ComponentCount = reader.ReadInt32();
                for ( var k = 0; k < keyframeCount; k++ )
                {
                    var frame = reader.ReadInt32();
                    var values = new float[track.ComponentCount];
                    for ( var c = 0; c < track.ComponentCount; c++ ) values[c] = reader.ReadSingle();
                    track.Frames.Add( frame );
                    track.Values.Add( values );
                    maxFrame = Math.Max( maxFrame, frame );
                }
                bone.Tracks.Add( track );
            }
            bones.Add( bone );
        }

        var frameCount = Math.Max( maxFrame + 1, (int) duration );
        if ( frameCount <= 0 ) frameCount = 1;

        using var outStream = File.Create( outPath );
        using var writer = new BinaryWriter( outStream );
        writer.Write( Encoding.ASCII.GetBytes( "OWANIM01" ) );
        writer.Write( (uint) bones.Count );
        writer.Write( (uint) frameCount );
        writer.Write( (float) fps );

        foreach ( var bone in bones )
        {
            var name = Encoding.UTF8.GetBytes( bone.Name ?? "" );
            writer.Write( (ushort) name.Length );
            writer.Write( name );
        }

        for ( var frame = 0; frame < frameCount; frame++ )
        {
            foreach ( var bone in bones )
            {
                var position = new Vector3( 0f, 0f, 0f );
                var rotation = Quaternion.Identity;
                var scale = new Vector3( 1f, 1f, 1f );

                foreach ( var track in bone.Tracks )
                {
                    if ( track.Frames.Count == 0 ) continue;
                    var value = Sample( track, frame );
                    if ( track.Type == 0 ) position = new Vector3( value[0], value[1], value[2] );
                    else if ( track.Type == 1 )
                    {
                        if ( value.Length >= 4 ) rotation = new Quaternion( value[0], value[1], value[2], value[3] );
                        else if ( value.Length == 3 ) rotation = Quaternion.CreateFromYawPitchRoll( value[0], value[1], value[2] );
                    }
                    else if ( track.Type == 2 ) scale = new Vector3( value[0], value[1], value[2] );
                }

                writer.Write( position.X ); writer.Write( position.Y ); writer.Write( position.Z );
                writer.Write( rotation.X ); writer.Write( rotation.Y ); writer.Write( rotation.Z ); writer.Write( rotation.W );
                writer.Write( scale.X ); writer.Write( scale.Y ); writer.Write( scale.Z );
            }
        }

        writer.Flush();
        Console.WriteLine( $"  frames={frameCount} -> {Path.GetFileName( outPath )} ({outStream.Length / 1024} KB)" );
        return 0;
    }

    static float[] Sample( Track track, int frame )
    {
        var frames = track.Frames;
        if ( frame <= frames[0] ) return track.Values[0];
        if ( frame >= frames[^1] ) return track.Values[^1];

        var index = 0;
        while ( index + 1 < frames.Count && frames[index + 1] <= frame ) index++;

        var f0 = frames[index];
        var f1 = frames[index + 1];
        var t = f1 == f0 ? 0f : ( frame - f0 ) / (float) ( f1 - f0 );
        var a = track.Values[index];
        var b = track.Values[index + 1];

        if ( track.Type == 1 && a.Length >= 4 && b.Length >= 4 )
        {
            var qa = new Quaternion( a[0], a[1], a[2], a[3] );
            var qb = new Quaternion( b[0], b[1], b[2], b[3] );
            var q = Quaternion.Normalize( Quaternion.Lerp( qa, qb, t ) );
            return new[] { q.X, q.Y, q.Z, q.W };
        }

        var result = new float[Math.Min( a.Length, b.Length )];
        for ( var i = 0; i < result.Length; i++ ) result[i] = a[i] + ( b[i] - a[i] ) * t;
        return result;
    }

    static string ReadString( BinaryReader reader )
    {
        var length = 0;
        var shift = 0;
        while ( true )
        {
            var b = reader.ReadByte();
            length |= ( b & 0x7F ) << shift;
            if ( ( b & 0x80 ) == 0 ) break;
            shift += 7;
            if ( shift > 28 ) throw new Exception( "bad uleb128 length" );
        }
        return Encoding.UTF8.GetString( reader.ReadBytes( length ) );
    }
}

