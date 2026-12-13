using System;
using System.Collections.Generic;
using System.Text.Json;
using Sandbox;
using Sandbox.Mounting;

namespace OwMount;

/// <summary>
/// Publishes every Overwatch map that was converted as a real mounted scene: the sandbox map picker lists
/// them under Mounts -> Overwatch and starting a game on one loads its geometry and colliders.
///
/// <see cref="SceneLoader{T}"/> gives us a fresh Scene with push semantics - the base class creates the
/// scene, calls <see cref="BuildScene"/> with it active, then turns it into a SceneFile. So this only has
/// to create GameObjects, exactly like the runtime placer does.
/// </summary>
public class OwMapLoader : SceneLoader<Overwatch.OverwatchMount>
{
	readonly string _file;
	readonly string _title;

	public OwMapLoader( string file, string title )
	{
		_file = file;
		_title = title;
	}

	public override string Title => _title;

	protected override void BuildScene()
	{
		var root = new GameObject( true, _title );
		var (spawned, missing) = OwMapPlacer.BuildInto( root, _file, true, out var centre );
		Log.Info( $"[overwatch] map {_file}: {spawned} placements, {missing} without a model" );

		// Where to put the player: the median of the *built* objects in world space. The raw placements have
		// a few far away outliers (backdrops, skyboxes) that would drag any average into the void.
		var centreWorld = root.WorldPosition;
		if ( root.Children.Count > 0 )
		{
			var xs = new List<float>();
			var ys = new List<float>();
			var zs = new List<float>();
			foreach ( var child in root.Children )
			{
				var p = child.WorldPosition;
				xs.Add( p.x ); ys.Add( p.y ); zs.Add( p.z );
			}
			xs.Sort(); ys.Sort(); zs.Sort();
			var middle = xs.Count / 2;
			centreWorld = new Vector3( xs[middle], ys[middle], zs[Math.Max( 0, (int) ( zs.Count * 0.05f ) )] );
		}

		var spawn = new GameObject( true, "Spawn" );
		spawn.WorldPosition = centreWorld + Vector3.Up * 200f;
		spawn.Components.Create<SpawnPoint>();

		// safety floor: the converted model set can be missing pieces, and a hole under the spawn would drop
		// the player out of the world
		var floor = new GameObject( true, "SafetyFloor" );
		floor.WorldPosition = centreWorld + Vector3.Down * 100f;
		floor.Components.Create<BoxCollider>().Scale = new Vector3( 8000f, 8000f, 100f );

		// the maps ship geometry only, so the scene brings its own sky and sun
		var environment = new GameObject( true, "Environment" );
		environment.Components.Create<SkyBox2D>();
		var sun = new GameObject( true, "Sun" );
		sun.WorldRotation = Rotation.From( new Angles( 55f, 45f, 0f ) );
		sun.Components.Create<DirectionalLight>();
	}
}
