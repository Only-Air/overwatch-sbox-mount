using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;

// Reads a TankLib .owmdl (see owm-formats/owmdl.txt and TankLib/ExportFormats/OverwatchModel.cs)
// and writes an OBJ + MTL + bones.json next to it. OBJ so anything can open it, bones.json for the
// s&box side that will need the skeleton and skin weights.
internal static class Program
{
    static int Main( string[] args )
    {
        if ( args.Length < 1 )
        {
            Console.WriteLine( "usage: OwObj <model.owmdl> [output.obj]" );
            return 2;
        }

        if ( args.Length >= 2 && args[0] == "mdump" ) return DumpMaterials( args[1] );

        if ( args.Length >= 2 && args[0] == "matinfo" )
        {
            var infoOut = args.Length > 2 ? args[2] : Path.ChangeExtension( args[1], ".matinfo.json" );
            return DumpMatInfo( args[1], infoOut );
        }

        if ( args.Length >= 2 && args[0] == "map" )
        {
            var mapIn = args[1];
            var mapOut = args.Length > 2 ? args[2] : Path.ChangeExtension( mapIn, ".map.json" );
            return OwMapExport.Run( mapIn, mapOut );
        }

        if ( args.Length >= 2 && args[0] == "anim" )
        {
            var clipIn = args[1];
            var clipOut = args.Length > 2 ? args[2] : Path.ChangeExtension( clipIn, ".anim.bin" );
            return AnimExport.Run( clipIn, clipOut );
        }

        if ( args.Length >= 2 && args[0] == "fbx" )
        {
            var fbxModel = OwModel.Read( args[1] );
            var fbxOut = args.Length > 2 ? args[2] : Path.ChangeExtension( args[1], ".fbx" );
            FbxExport.Write( fbxOut, fbxModel );
            Console.WriteLine( $"{Path.GetFileName( fbxOut )}: bones={fbxModel.Bones.Count} meshes={fbxModel.Meshes.Count} vertices={fbxModel.Meshes.Sum( m => m.Vertices.Length )}" );
            return 0;
        }

        var path = args[0];
        var outPath = args.Length > 1 ? args[1] : Path.ChangeExtension( path, ".obj" );
        var dir = Path.GetDirectoryName( Path.GetFullPath( path ) );

        var model = OwModel.Read( path );
        Console.WriteLine( $"{Path.GetFileName( path )}: bones={model.Bones.Count} meshes={model.Meshes.Count} hardpoints={model.Hardpoints.Count}" );

        var totalVerts = model.Meshes.Sum( m => m.Vertices.Length );
        var totalTris = model.Meshes.Sum( m => m.TriangleIndexCount );
        Console.WriteLine( $"  vertices={totalVerts} triangles={totalTris}" );
        foreach ( var mesh in model.Meshes )
            Console.WriteLine( $"    {mesh.Name,-28} verts={mesh.Vertices.Length,7} tris={mesh.TriangleIndexCount / 3,7} uv={mesh.UvCount} bones/vertex={mesh.BoneIndexCount} material=0x{mesh.Material:X16}" );

        WriteObj( outPath, model );
        WriteBones( Path.ChangeExtension( outPath, ".bones.json" ), model );
        WriteSkin( Path.ChangeExtension( outPath, ".skin.bin" ), model );
        Console.WriteLine( $"wrote {outPath}" );
        return 0;
    }

    // Binary skin weights for the s&box side: every OBJ vertex index (meshes in file order) maps to up
    // to four bone indices and weights. Whole thing is little endian.
    //   "OWSKIN01" | u32 boneCount | u32 vertexCount | u32 meshCount
    //   per mesh: u32 vertexStart | u32 vertexCount | u32 triangles | u64 material | u16 nameLength | name
    //   vertexCount * 4 x u16 bone indices
    //   vertexCount * 4 x f32 weights
    static int WriteSkin( string outPath, OwModel model )
    {
        const int maxInfluences = 4;
        var totalVertices = model.Meshes.Sum( m => m.Vertices.Length );

        using var stream = File.Create( outPath );
        using var writer = new BinaryWriter( stream );
        writer.Write( Encoding.ASCII.GetBytes( "OWSKIN01" ) );
        writer.Write( (uint) model.Bones.Count );
        writer.Write( (uint) totalVertices );
        writer.Write( (uint) model.Meshes.Count );

        var start = 0;
        foreach ( var mesh in model.Meshes )
        {
            writer.Write( (uint) start );
            writer.Write( (uint) mesh.Vertices.Length );
            writer.Write( (uint) ( mesh.TriangleIndexCount / 3 ) );
            writer.Write( mesh.Material );
            var name = Encoding.UTF8.GetBytes( mesh.Name ?? "" );
            writer.Write( (ushort) name.Length );
            writer.Write( name );
            start += mesh.Vertices.Length;
        }

        foreach ( var mesh in model.Meshes )
        {
            foreach ( var vertex in mesh.Vertices )
            {
                for ( var i = 0; i < maxInfluences; i++ )
                    writer.Write( vertex.BoneIndices is not null && i < vertex.BoneIndices.Length ? vertex.BoneIndices[i] : (ushort) 0 );
            }
        }

        foreach ( var mesh in model.Meshes )
        {
            foreach ( var vertex in mesh.Vertices )
            {
                for ( var i = 0; i < maxInfluences; i++ )
                    writer.Write( vertex.BoneWeights is not null && i < vertex.BoneWeights.Length ? vertex.BoneWeights[i] : ( i == 0 ? 1f : 0f ) );
            }
        }

        writer.Flush();
        var size = stream.Length;
        Console.WriteLine( $"  skin: {totalVertices} vertices x {maxInfluences} influences -> {Path.GetFileName( outPath )} ({size / 1024} KB)" );
        return 0;
    }


    // Dumps every .owmat next to a model: shader id, textures and statics, so we can build .vmat files.
    static int DumpMaterials( string modelPath )
    {
        var dir = Path.GetDirectoryName( Path.GetFullPath( modelPath ) );
        var mats = Directory.GetFiles( Path.Combine( dir, "Materials" ), "*.owmat" );
        foreach ( var mat in mats )
        {
            using var reader = new BinaryReader( File.OpenRead( mat ) );
            var major = reader.ReadUInt16();
            var minor = reader.ReadUInt16();
            var type = reader.ReadUInt32();
            Console.WriteLine( $"{Path.GetFileName( mat )}: v{major}.{minor} type={type}" );
            if ( type != 0 ) continue;

            var textureCount = reader.ReadUInt64();
            var staticCount = reader.ReadUInt64();
            var shaderId = reader.ReadUInt32();
            Console.WriteLine( $"  textures={textureCount} statics={staticCount} shader=0x{shaderId:X8}" );
            for ( ulong i = 0; i < textureCount; i++ )
            {
                var length = ReadUleb( reader );
                var path = Encoding.ASCII.GetString( reader.ReadBytes( length ) );
                var id = reader.ReadUInt32();
                Console.WriteLine( $"    tex {id:X8} {path}" );
            }
            for ( ulong i = 0; i < staticCount; i++ )
            {
                var id = reader.ReadUInt32();
                var size = reader.ReadUInt32();
                reader.ReadBytes( (int) size );
                Console.WriteLine( $"    static {id:X8} bytes={size}" );
            }
        }
        return 0;
    }

    static int ReadUleb( BinaryReader reader )
    {
        var result = 0;
        var shift = 0;
        while ( true )
        {
            var b = reader.ReadByte();
            result |= ( b & 0x7F ) << shift;
            if ( ( b & 0x80 ) == 0 ) break;
            shift += 7;
        }
        return result;
    }

    // --- material mapping -----------------------------------------------------------------------
    //
    // Submesh -> material is a two step hop that neither the .owmdl nor the .owmat names directly:
    //
    //   .owmdl           each submesh carries a 64 bit material *key*
    //   ModelLooks/*.owmat   key -> ..\..\Materials\<id>.owmat        (v3.0, type 1)
    //   Materials/<id>.owmat  shader + textures (hash -> ..\Textures\<id>.png) + statics (type 0)
    //
    // This writes that chain out as JSON so the s&box side can give every submesh its own vmat.
    static int DumpMatInfo( string modelPath, string outPath )
    {
        var model = OwModel.Read( modelPath );
        var dir = Path.GetDirectoryName( Path.GetFullPath( modelPath ) ) ?? ".";

        var lookMap = new Dictionary<ulong, string>();
        if ( !string.IsNullOrEmpty( model.Look ) )
        {
            var lookFile = Path.Combine( dir, model.Look.Replace( '\\', '/' ) );
            if ( File.Exists( lookFile ) ) ReadLook( lookFile, lookMap );
            else Console.WriteLine( $"  (no look file at {lookFile})" );

            // A model can ship more than one look (skin variants, first/third person). Submeshes that the
            // model's own look does not name are usually covered by a sibling look, so merge them all.
            var lookDir = Path.GetDirectoryName( lookFile );
            if ( Directory.Exists( lookDir ) )
                foreach ( var other in Directory.GetFiles( lookDir, "*.owmat" ) )
                    if ( !string.Equals( Path.GetFullPath( other ), Path.GetFullPath( lookFile ), StringComparison.OrdinalIgnoreCase ) )
                        ReadLook( other, lookMap );

            foreach ( var entry in lookMap )
                Console.WriteLine( $"    look key {entry.Key:X16} -> {entry.Value}" );
        }

        var materials = new Dictionary<string, (uint shader, List<(uint hash, string path)> textures)>();
        var submeshes = new StringBuilder();
        var cache = new List<string>();

        for ( var i = 0; i < model.Meshes.Count; i++ )
        {
            var mesh = model.Meshes[i];
            lookMap.TryGetValue( mesh.Material, out var materialPath );

            if ( materialPath is not null && !materials.ContainsKey( materialPath ) )
                materials[materialPath] = ReadMaterial( ResolveMaterial( dir, model.Look, materialPath ) );

            materials.TryGetValue( materialPath ?? "", out var material );
            if ( material.textures is null ) material = (0u, new List<(uint, string)>());

            if ( i > 0 ) submeshes.Append( "," );
            submeshes.Append( "\n    { " );
            submeshes.Append( $"\"index\": {i}, \"name\": \"{Escape( mesh.Name )}\", " );
            submeshes.Append( $"\"key\": \"{mesh.Material:X16}\", " );
            submeshes.Append( $"\"material\": \"{Escape( materialPath ?? "" )}\", " );
            submeshes.Append( $"\"shader\": \"{material.shader:X8}\", " );
            submeshes.Append( "\"textures\": [" );

            var first = true;
            var materialFile = ResolveMaterial( dir, model.Look, materialPath ?? "" );
            var materialDir = Path.GetDirectoryName( materialFile ) ?? dir;
            foreach ( var (hash, path) in material.textures )
            {
                var full = Path.GetFullPath( Path.Combine( materialDir, path.Replace( '\\', '/' ) ) );
                var size = ReadPngSize( full, out var bytes );
                if ( !cache.Contains( full ) ) cache.Add( full );
                if ( !first ) submeshes.Append( ", " );
                first = false;
                submeshes.Append( $"{{ \"hash\": \"{hash:X8}\", \"path\": \"{Escape( path )}\", \"w\": {size.X}, \"h\": {size.Y}, \"bytes\": {bytes} }}" );
                Console.WriteLine( $"    {mesh.Name} tex {hash:X8} {size.X}x{size.Y} {bytes / 1024} KB {Path.GetFileName( path )}" );
            }
            submeshes.Append( "] }" );
        }

        var json = new StringBuilder();
        json.Append( "{\n" );
        json.Append( $"  \"model\": \"{Escape( model.Name ?? Path.GetFileNameWithoutExtension( modelPath ) )}\",\n" );
        json.Append( $"  \"look\": \"{Escape( model.Look ?? "" )}\",\n" );
        json.Append( "  \"submeshes\": [" ).Append( submeshes ).Append( "\n  ]\n}\n" );
        File.WriteAllText( outPath, json.ToString() );

        Console.WriteLine( $"  {Path.GetFileName( modelPath )}: {model.Meshes.Count} submeshes, {lookMap.Count} material keys, {materials.Count} materials -> {Path.GetFileName( outPath )}" );
        return 0;
    }

    // The look file names materials as "..\..\Materials\<id>.owmat". Which directory that is relative
    // to depends on how DataTool laid the export out, so resolve by trying the plausible bases and
    // keeping the first file that exists.
    static string ResolveMaterial( string modelDir, string lookRelative, string materialRelative )
    {
        var relative = materialRelative.Replace( '\\', '/' );
        var fileName = Path.GetFileName( relative );
        var lookDir = Path.Combine( modelDir, Path.GetDirectoryName( ( lookRelative ?? "" ).Replace( '\\', '/' ) ) ?? "" );
        var candidates = new[]
        {
            Path.Combine( modelDir, "Materials", fileName ),
            Path.Combine( modelDir, relative ),
            Path.Combine( lookDir, relative ),
            Path.Combine( lookDir, "../..", relative ),
            Path.Combine( modelDir, "..", relative ),
        };
        foreach ( var candidate in candidates )
        {
            var full = Path.GetFullPath( candidate );
            if ( File.Exists( full ) ) return full;
        }
        return Path.GetFullPath( candidates[0] );
    }

    static string Escape( string value ) => ( value ?? "" ).Replace( "\\", "\\\\" ).Replace( "\"", "\\\"" );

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
        }
        return Encoding.ASCII.GetString( reader.ReadBytes( length ) );
    }

    // The look file writes its entry count as a 4 byte count in the files this build of DataTool
    // produces, but the writer code asks for LongCount(), so try both and keep whichever consumes the
    // file exactly *and* yields plausible printable paths.
    static void ReadLook( string path, Dictionary<ulong, string> map )
    {
        var bytes = File.ReadAllBytes( path );
        foreach ( var countWidth in new[] { 8, 4 } )
        {
            try
            {
                using var stream = new MemoryStream( bytes );
                using var reader = new BinaryReader( stream );
                reader.ReadUInt16(); reader.ReadUInt16();
                var type = reader.ReadUInt32();
                if ( type != 1 ) return;
                var count = countWidth == 4 ? reader.ReadUInt32() : (uint) reader.ReadInt64();
                var entries = new Dictionary<ulong, string>();
                var sane = true;
                for ( var i = 0; i < count; i++ )
                {
                    var key = reader.ReadUInt64();
                    var value = ReadString( reader );
                    if ( !IsPlausiblePath( value ) ) { sane = false; break; }
                    entries[key] = value;
                }
                if ( !sane || stream.Position != bytes.Length ) continue;
                foreach ( var entry in entries ) map[entry.Key] = entry.Value;
                return;
            }
            catch ( Exception ) { }
        }
        Console.WriteLine( $"  (could not parse look file {Path.GetFileName( path )}, {bytes.Length} bytes)" );
    }

    static bool IsPlausiblePath( string value )
    {
        if ( string.IsNullOrEmpty( value ) || value.Length > 400 ) return false;
        if ( !value.EndsWith( ".owmat", StringComparison.OrdinalIgnoreCase ) ) return false;
        foreach ( var c in value )
            if ( c < 0x20 || c > 0x7E ) return false;
        return true;
    }

    static (uint shader, List<(uint, string)> textures) ReadMaterial( string path )
    {
        var textures = new List<(uint, string)>();
        if ( !File.Exists( path ) ) return (0, textures);
        using var reader = new BinaryReader( File.OpenRead( path ) );
        reader.ReadUInt16(); reader.ReadUInt16();
        var type = reader.ReadUInt32();
        if ( type != 0 ) return (0, textures);
        var textureCount = reader.ReadUInt64();
        var staticCount = reader.ReadUInt64();
        var shader = reader.ReadUInt32();
        for ( ulong i = 0; i < textureCount; i++ )
        {
            var length = ReadUleb( reader );
            var texturePath = Encoding.ASCII.GetString( reader.ReadBytes( length ) );
            var id = reader.ReadUInt32();
            textures.Add( (id, texturePath) );
        }
        return ((uint) shader, textures);
    }

    static (int X, int Y) ReadPngSize( string path, out long bytes )
    {
        bytes = 0;
        if ( !File.Exists( path ) ) return (0, 0);
        bytes = new FileInfo( path ).Length;
        using var reader = new BinaryReader( File.OpenRead( path ) );
        if ( reader.ReadUInt64() != 0x0A1A0A0D474E5089 ) return (0, 0);   // PNG signature
        reader.ReadUInt32();                                              // IHDR length
        var chunk = reader.ReadUInt32();
        if ( chunk != 0x52444849 ) return (0, 0);                         // "IHDR"
        return ((int) ReadBigEndian( reader ), (int) ReadBigEndian( reader ));
    }

    static uint ReadBigEndian( BinaryReader reader )
    {
        var bytes = reader.ReadBytes( 4 );
        return (uint) ( bytes[0] << 24 | bytes[1] << 16 | bytes[2] << 8 | bytes[3] );
    }

    static void WriteObj( string outPath, OwModel model )

    {
        var mtlPath = Path.ChangeExtension( outPath, ".mtl" );
        var sb = new StringBuilder();
        var mtl = new StringBuilder();
        sb.AppendLine( "# exported from a Tale of Two Wastelands... no, from an Overwatch .owmdl" );

        var baseName = Path.GetFileNameWithoutExtension( outPath );
        var vertexOffset = 1;
        var normalOffset = 1;
        var uvOffset = 1;

        for ( var meshIndex = 0; meshIndex < model.Meshes.Count; meshIndex++ )
        {
            var mesh = model.Meshes[meshIndex];
            var materialName = $"mat_{meshIndex}_{mesh.Material:X16}";
            sb.AppendLine( $"o {mesh.Name}" );
            sb.AppendLine( $"usemtl {materialName}" );

            foreach ( var v in mesh.Vertices )
                sb.AppendLine( $"v {F( v.Position.Y )} {F( v.Position.Z )} {F( v.Position.X )}" );
            foreach ( var v in mesh.Vertices )
                sb.AppendLine( $"vn {F( v.Normal.Y )} {F( v.Normal.Z )} {F( v.Normal.X )}" );
            foreach ( var v in mesh.Vertices )
                sb.AppendLine( $"vt {F( v.Uv.X )} {F( 1 - v.Uv.Y )}" );

            for ( var i = 0; i + 2 < mesh.TriangleIndexCount; i += 3 )
            {
                var a = vertexOffset + mesh.Indices[i];
                var b = vertexOffset + mesh.Indices[i + 1];
                var c = vertexOffset + mesh.Indices[i + 2];
                var na = normalOffset + mesh.Indices[i];
                var nb = normalOffset + mesh.Indices[i + 1];
                var nc = normalOffset + mesh.Indices[i + 2];
                var ta = uvOffset + mesh.Indices[i];
                var tb = uvOffset + mesh.Indices[i + 1];
                var tc = uvOffset + mesh.Indices[i + 2];
                sb.AppendLine( $"f {a}/{ta}/{na} {b}/{tb}/{nb} {c}/{tc}/{nc}" );
            }

            vertexOffset += mesh.Vertices.Length;
            normalOffset += mesh.Vertices.Length;
            uvOffset += mesh.Vertices.Length;

            mtl.AppendLine( $"newmtl {materialName}" );
            mtl.AppendLine( "Kd 0.800 0.800 0.800" );
            mtl.AppendLine( "Ka 0.200 0.200 0.200" );
            mtl.AppendLine( "d 1.0" );
            mtl.AppendLine( "illum 2" );
            mtl.AppendLine();
            _ = baseName;
        }

        sb.AppendLine( $"mtllib {Path.GetFileName( mtlPath )}" );
        File.WriteAllText( outPath, sb.ToString() );
        File.WriteAllText( mtlPath, mtl.ToString() );
    }

    static void WriteBones( string outPath, OwModel model )
    {
        var sb = new StringBuilder();
        sb.AppendLine( "{" );
        sb.AppendLine( $"  \"index\": {model.Index}," );
        sb.AppendLine( $"  \"name\": \"{model.Name}\"," );
        sb.AppendLine( "  \"bones\": [" );
        for ( var i = 0; i < model.Bones.Count; i++ )
        {
            var b = model.Bones[i];
            var comma = i + 1 < model.Bones.Count ? "," : "";
            sb.AppendLine( $"    {{ \"index\": {i}, \"name\": \"{b.Name}\", \"parent\": {b.Parent}, " +
                           $"\"position\": [{F( b.Position.X )}, {F( b.Position.Y )}, {F( b.Position.Z )}], " +
                           $"\"scale\": [{F( b.Scale.X )}, {F( b.Scale.Y )}, {F( b.Scale.Z )}], " +
                           $"\"euler\": [{F( b.Euler.X )}, {F( b.Euler.Y )}, {F( b.Euler.Z )}] }}{comma}" );
        }
        sb.AppendLine( "  ]," );
        sb.AppendLine( "  \"meshes\": [" );
        for ( var i = 0; i < model.Meshes.Count; i++ )
        {
            var m = model.Meshes[i];
            var comma = i + 1 < model.Meshes.Count ? "," : "";
            sb.AppendLine( $"    {{ \"name\": \"{m.Name}\", \"material\": \"{m.Material:X16}\", \"vertices\": {m.Vertices.Length}, " +
                           $"\"triangles\": {m.TriangleIndexCount / 3}, \"uv\": {m.UvCount}, \"bonesPerVertex\": {m.BoneIndexCount} }}{comma}" );
        }
        sb.AppendLine( "  ]" );
        sb.AppendLine( "}" );
        File.WriteAllText( outPath, sb.ToString() );
    }

    static string F( float v ) => v.ToString( "0.######", CultureInfo.InvariantCulture );
}

internal sealed class OwModel
{
    public ushort Major, Minor;
    public string Look, Name;
    public uint Index;
    public sealed class Bone
    {
        public string Name;
        public short Parent;
        public Vector3 Position, Scale, Euler;
    }

    public sealed class Vertex
    {
        public Vector3 Position, Normal;
        public Vector4 Tangent;
        public Vector2 Uv;
        public ushort[] BoneIndices;
        public float[] BoneWeights;
        public Vector4 Color1, Color2;
    }

    public sealed class Mesh
    {
        public string Name;
        public ulong Material;
        public byte UvCount;
        public int VertexCount, DeclaredTriangles, BoneIndexCount, TriangleIndexCount;
        public Vertex[] Vertices;
        public int[] Indices;
    }

    public sealed class Hardpoint
    {
        public string Name, Bone;
        public Vector3 Position;
        public Quaternion Rotation;
    }

    public readonly List<Bone> Bones = new();
    public readonly List<Mesh> Meshes = new();
    public readonly List<Hardpoint> Hardpoints = new();

    public static OwModel Read( string path )
    {
        using var stream = File.OpenRead( path );
        using var reader = new BinaryReader( stream );
        var model = new OwModel
        {
            Major = reader.ReadUInt16(),
            Minor = reader.ReadUInt16(),
        };
        model.Look = ReadString( reader );
        model.Name = ReadString( reader );
        model.Index = reader.ReadUInt32();
        var boneCount = reader.ReadUInt16();
        var meshCount = reader.ReadUInt32();
        var hardpointCount = reader.ReadUInt32();

        for ( var i = 0; i < boneCount; i++ )
            model.Bones.Add( new Bone
            {
                Name = ReadString( reader ),
                Parent = reader.ReadInt16(),
                Position = ReadVector3( reader ),
                Scale = ReadVector3( reader ),
                Euler = ReadVector3( reader ),
            } );

        for ( var i = 0; i < meshCount; i++ )
        {
            var mesh = new Mesh
            {
                Name = ReadString( reader ),
                Material = reader.ReadUInt64(),
                UvCount = reader.ReadByte(),
                VertexCount = reader.ReadInt32(),
                DeclaredTriangles = reader.ReadInt32(),
                BoneIndexCount = reader.ReadByte(),
            };

            var vertices = new Vertex[mesh.VertexCount];
            for ( var v = 0; v < mesh.VertexCount; v++ )
                vertices[v] = new Vertex { Position = ReadVector3( reader ) };
            for ( var v = 0; v < mesh.VertexCount; v++ )
                vertices[v].Normal = ReadVector3( reader );
            for ( var v = 0; v < mesh.VertexCount; v++ )
                vertices[v].Tangent = new Vector4( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() );
            for ( var u = 0; u < mesh.UvCount; u++ )
                for ( var v = 0; v < mesh.VertexCount; v++ )
                {
                    var uv = new Vector2( reader.ReadSingle(), reader.ReadSingle() );
                    if ( u == 0 ) vertices[v].Uv = uv;
                }

            if ( mesh.BoneIndexCount > 0 )
            {
                for ( var v = 0; v < mesh.VertexCount; v++ )
                {
                    vertices[v].BoneIndices = new ushort[mesh.BoneIndexCount];
                    for ( var k = 0; k < mesh.BoneIndexCount; k++ )
                        vertices[v].BoneIndices[k] = reader.ReadUInt16();
                }
                for ( var v = 0; v < mesh.VertexCount; v++ )
                {
                    vertices[v].BoneWeights = new float[mesh.BoneIndexCount];
                    for ( var k = 0; k < mesh.BoneIndexCount; k++ )
                        vertices[v].BoneWeights[k] = reader.ReadSingle();
                }
            }

            for ( var v = 0; v < mesh.VertexCount; v++ )
                vertices[v].Color1 = new Vector4( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() );
            for ( var v = 0; v < mesh.VertexCount; v++ )
                vertices[v].Color2 = new Vector4( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() );

            mesh.Vertices = vertices;

            // The writer emits IndicesToDraw/3 triangles, which can be fewer than the declared count.
            var remaining = stream.Length - stream.Position;
            var triangles = Math.Min( mesh.DeclaredTriangles, (int) ( remaining / 12 ) );
            mesh.Indices = new int[triangles * 3];
            for ( var t = 0; t < triangles * 3; t++ )
                mesh.Indices[t] = reader.ReadInt32();
            mesh.TriangleIndexCount = triangles * 3;

            model.Meshes.Add( mesh );
        }

        for ( var i = 0; i < hardpointCount; i++ )
        {
            var hp = new Hardpoint
            {
                Name = ReadString( reader ),
                Bone = ReadString( reader ),
                Position = ReadVector3( reader ),
            };
            hp.Rotation = new Quaternion( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() );
            model.Hardpoints.Add( hp );
        }

        return model;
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
        }
        return Encoding.ASCII.GetString( reader.ReadBytes( length ) );
    }

    static Vector3 ReadVector3( BinaryReader reader ) =>
        new( reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle() );
}

