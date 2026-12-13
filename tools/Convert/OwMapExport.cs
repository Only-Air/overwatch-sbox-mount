using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;

/// <summary>
/// Reads an OWLib `.owmap` (written by DataTool/SaveLogic/Map.cs) and writes the placements as JSON:
/// which model goes where. That is the piece a map mount needs - the map itself is a few thousand
/// ordinary .owmdl models with transforms.
///
/// Layout, following the writer:
///   u16 major | u16 minor | string name
///   u32 modelGroupCount | u32 detailCount | u32 lightCount
///   modelGroupCount x { string model | u32 groupCount x { string material | u32 entryCount x { v3 pos, v3 scale, q4 rot } } }
///   detailCount     x { string model | string material | v3 pos | v3 scale | q4 rot }
///   lightCount      x { ... lights, not parsed }
/// </summary>
internal static class OwMapExport
{
    sealed class Placement
    {
        public string Model;
        public string Material;
        public float[] Position = new float[3];
        public float[] Scale = new float[3];
        public float[] Rotation = new float[4];
    }

    public static int Run( string mapPath, string outPath )
    {
        using var stream = File.OpenRead( mapPath );
        using var reader = new BinaryReader( stream );

        var major = reader.ReadUInt16();
        var minor = reader.ReadUInt16();
        var name = reader.ReadString();
        var modelGroupCount = reader.ReadUInt32();
        var detailCount = reader.ReadUInt32();
        var lightCount = reader.ReadUInt32();

        Console.WriteLine( $"{Path.GetFileName( mapPath )}: v{major}.{minor} name='{name}' groups={modelGroupCount} details={detailCount} lights={lightCount}" );

        var placements = new List<Placement>();

        // Model groups: one model, several material groups, each with placements.
        for ( var g = 0; g < modelGroupCount; g++ )
        {
            var model = reader.ReadString();
            var groupCount = reader.ReadUInt32();
            for ( var j = 0; j < groupCount; j++ )
            {
                var material = reader.ReadString();
                var entryCount = reader.ReadUInt32();
                for ( var k = 0; k < entryCount; k++ )
                    placements.Add( ReadPlacement( reader, model, material ) );
            }
        }

        // Single models, placeable models and entities all share one record layout.
        for ( var i = 0; i < detailCount; i++ )
        {
            var model = reader.ReadString();
            var material = reader.ReadString();
            placements.Add( ReadPlacement( reader, model, material ) );
        }

        var models = new SortedDictionary<string, int>( StringComparer.Ordinal );
        foreach ( var p in placements )
        {
            var key = p.Model ?? "";
            models[key] = models.TryGetValue( key, out var count ) ? count + 1 : 1;
        }

        Console.WriteLine( $"  placements={placements.Count} uniqueModels={models.Count}" );
        foreach ( var pair in new List<KeyValuePair<string, int>>( models ) )
            if ( placements.Count > 0 )
            {
                Console.WriteLine( $"    {pair.Value,6} x {Path.GetFileName( pair.Key )}" );
                break;
            }

        using var outStream = File.Create( outPath );
        using var writer = new Utf8JsonWriter( outStream, new JsonWriterOptions { Indented = true } );
        writer.WriteStartObject();
        writer.WriteString( "name", name );
        writer.WriteNumber( "placementCount", placements.Count );
        writer.WriteNumber( "uniqueModelCount", models.Count );
        writer.WriteStartArray( "models" );
        foreach ( var pair in models )
        {
            writer.WriteStartObject();
            writer.WriteString( "path", pair.Key );
            writer.WriteNumber( "count", pair.Value );
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteStartArray( "placements" );
        foreach ( var p in placements )
        {
            writer.WriteStartObject();
            writer.WriteString( "model", p.Model );
            writer.WriteString( "material", p.Material );
            writer.WriteStartArray( "position" ); foreach ( var v in p.Position ) writer.WriteNumberValue( Math.Round( v, 4 ) ); writer.WriteEndArray();
            writer.WriteStartArray( "scale" ); foreach ( var v in p.Scale ) writer.WriteNumberValue( Math.Round( v, 4 ) ); writer.WriteEndArray();
            writer.WriteStartArray( "rotation" ); foreach ( var v in p.Rotation ) writer.WriteNumberValue( Math.Round( v, 4 ) ); writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();

        Console.WriteLine( $"  wrote {Path.GetFileName( outPath )} ({outStream.Length / 1024} KB)" );
        return 0;
    }

    static Placement ReadPlacement( BinaryReader reader, string model, string material )
    {
        var placement = new Placement { Model = model, Material = material };
        for ( var i = 0; i < 3; i++ ) placement.Position[i] = reader.ReadSingle();
        for ( var i = 0; i < 3; i++ ) placement.Scale[i] = reader.ReadSingle();
        for ( var i = 0; i < 4; i++ ) placement.Rotation[i] = reader.ReadSingle();
        return placement;
    }
}
