namespace Overwatch;

/// <summary>
/// Mounted Source maps are built at runtime: <c>SceneLoader.Load</c> builds a temporary scene, writes it out
/// as a scene file and loads that, so nothing ever bakes <c>navmesh/baked.navdata</c> for them and
/// <see cref="Scene.NavMesh"/> stays empty. Zombies then have nothing to path on.
/// This component is saved with the map scene and builds a navmesh from the world collision once it loads.
/// </summary>
public sealed class OverwatchMapNavigation : Component
{
	/// <summary>Agent hull radius, in metres (Overwatch models are metric).</summary>
	[Property] public float AgentRadius { get; set; } = 0.35f;

	/// <summary>Agent hull height, in metres.</summary>
	[Property] public float AgentHeight { get; set; } = 1.8f;

	/// <summary>Tallest step an agent walks up without jumping.</summary>
	[Property] public float AgentStepSize { get; set; } = 0.4f;

	/// <summary>Steepest slope a zombie walks up, in degrees.</summary>
	[Property] public float AgentMaxSlope { get; set; } = 45f;

	private bool _built;

	protected override void OnStart()
	{
		BuildNavigation();
	}

	private async void BuildNavigation()
	{
		if ( _built )
			return;

		var navmesh = Scene?.NavMesh;
		if ( navmesh is null )
		{
			Log.Warning( "[overwatch] scene has no navmesh system; zombies will not path on this map" );
			return;
		}

		_built = true;
		navmesh.AgentRadius = AgentRadius;
		navmesh.AgentHeight = AgentHeight;
		navmesh.AgentStepSize = AgentStepSize;
		navmesh.AgentMaxSlope = AgentMaxSlope;
		navmesh.SetDirty();

		try
		{
			var generated = await navmesh.Generate( Scene.PhysicsWorld );
			Log.Info( $"[overwatch] navmesh generated={generated} bounds={navmesh.Bounds} agent={AgentRadius}x{AgentHeight}" );
		}
		catch ( System.Exception e )
		{
			Log.Warning( $"[overwatch] navmesh generation failed: {e}" );
		}
	}
}



