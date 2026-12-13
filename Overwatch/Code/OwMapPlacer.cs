using System;
using System.Collections.Generic;
using System.Text.Json;

namespace OwMount;

/// <summary>
/// Builds a whole Overwatch map at runtime. The mount ships every model the map uses as
/// <c>models/ow/m_&lt;guid&gt;.vmdl</c>, and the converter writes the placements of the .owmap as
/// <c>overwatch/&lt;map&gt;.map.json</c> into the data folder:
///
/// <code>
/// { "placements": [ { "model": "Models\\00000000109F.00C\\00000000109F.owmdl",
///                    "position": [x,y,z], "scale": [x,y,z], "rotation": [x,y,z,w] }, ... ] }
/// </code>
///
/// Overwatch and s&amp;box are both Z up and the OBJ conversion ends up identity, so a placement is
/// position * 39.37008 (metres to Source inches), the quaternion as is, and the scale as is.
/// </summary>
public static class OwMapPlacer
{
	/// <summary>OW metres to Source inches - the same factor the models were scaled with.</summary>
	public const float MetersToUnits = 39.37008f;

	/// <summary>Spawns one map file from the data folder under <paramref name="parent"/>.</summary>
	public static GameObject Spawn( string mapFile = "training.map.json", bool colliders = true, string rootName = "overwatch_map" )
	{
		var scene = Game.ActiveScene;
		if ( scene is null ) return null;

		var root = new GameObject( true, rootName );
		BuildInto( root, mapFile, colliders, out _ );
		return root;
	}

	/// <summary>
	/// Fills <paramref name="root"/> with the map's placements. Used both by the runtime placer and by the
	/// mounted scene loader, which calls it with the scene the engine just created for us.
	///
	/// Axes: the .owmap stores placements Y-up (a training range is 3756 x 401 x 2566 in file units - Y is
	/// the short, vertical one) while the models are Z-up, so the root gets +90 about X and every model
	/// instance gets -90 about X. The two cancel for a model, and a map position (x, y, z) ends up at
	/// (x, -z, y) - height goes to Z.
	/// </summary>
	public static (int Spawned, int Missing) BuildInto( GameObject root, string mapFile, bool colliders, out Vector3 centroid )
	{
		centroid = Vector3.Zero;
		var data = FileSystem.Data;
		var dataPath = mapFile.StartsWith( OwContent.DataRoot + "/" ) ? mapFile : OwContent.DataRoot + "/" + mapFile;
		if ( data is null || !data.FileExists( dataPath ) )
		{
			Log.Warning( $"[overwatch] map file '{dataPath}' is not in the data folder" );
			return (0, 0);
		}

		using var doc = JsonDocument.Parse( data.ReadAllText( dataPath ) );
		if ( !doc.RootElement.TryGetProperty( "placements", out var placements ) ) return (0, 0);

		root.LocalRotation = Rotation.FromAxis( Vector3.Forward, 90f );
		var modelCompensation = Rotation.FromAxis( Vector3.Forward, -90f );

		var models = new Dictionary<string, Model>();
		var xs = new List<float>();
		var ys = new List<float>();
		var zs = new List<float>();
		var spawned = 0;
		var missing = 0;

		foreach ( var placement in placements.EnumerateArray() )
		{
			var modelPath = placement.GetProperty( "model" ).GetString() ?? "";
			var file = modelPath.Replace( '\\', '/' );
			var ident = file.Substring( file.LastIndexOf( '/' ) + 1 ).Split( '.' )[0];
			if ( ident.Length != 12 ) continue;               // entities and lights have other GUIDs

			var name = "m_" + ident;
			if ( !models.TryGetValue( name, out var model ) )
			{
				model = Model.Load( "models/ow/" + name + ".vmdl" );
				models[name] = model;
			}
			// a model that is not in the mount comes back as the error placeholder, not as a null
			if ( model is null || !model.IsValid || model.IsError ) { missing++; continue; }

			var position = placement.GetProperty( "position" );
			var scale = placement.GetProperty( "scale" );
			var rotation = placement.GetProperty( "rotation" );

			xs.Add( position[0].GetSingle() );
			ys.Add( position[1].GetSingle() );
			zs.Add( position[2].GetSingle() );

			var go = new GameObject( true, name );
			go.Parent = root;
			go.LocalPosition = new Vector3( position[0].GetSingle(), position[1].GetSingle(), position[2].GetSingle() ) * MetersToUnits;
			go.LocalRotation = new Rotation( rotation[0].GetSingle(), rotation[1].GetSingle(), rotation[2].GetSingle(), rotation[3].GetSingle() ) * modelCompensation;
			go.LocalScale = new Vector3( scale[0].GetSingle(), scale[1].GetSingle(), scale[2].GetSingle() );

			go.Components.Create<ModelRenderer>().Model = model;
			if ( colliders ) go.Components.Create<ModelCollider>().Model = model;
			spawned++;
		}

		Log.Info( $"[overwatch] map {mapFile}: spawned {spawned} placements, {missing} had no model in the mount" );

		// robust centre for a spawn point: the median of each axis, so a handful of far away props cannot
		// drag the spawn into the void
		if ( xs.Count > 0 )
		{
			xs.Sort(); ys.Sort(); zs.Sort();
			var middle = xs.Count / 2;
			centroid = new Vector3( xs[middle], ys[middle], zs[middle] ) * MetersToUnits;
		}
		return (spawned, missing);
	}

	/// <summary>Console command: <c>ow_map</c> spawns the training range in front of the player.</summary>
	[ConCmd( "ow_map" )]
	public static void SpawnTrainingMap()
	{
		var root = Spawn( "training.map.json", true );
		if ( root is null ) return;
		var camera = Game.ActiveScene?.Camera;
		if ( camera is not null ) root.WorldPosition = camera.WorldPosition + camera.WorldRotation.Forward * 200f;
	}
}

/// <summary>Drop this on an object (editor or spawn menu) to build the map when the scene starts.</summary>
public sealed class OwMap : Component
{
	[Property] public string MapFile { get; set; } = "training.map.json";
	[Property] public bool Colliders { get; set; } = true;

	protected override void OnStart()
	{
		OwMapPlacer.Spawn( MapFile, Colliders, GameObject.Name + "_map" );
	}
}

