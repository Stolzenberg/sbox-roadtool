using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

public sealed partial class RoadNetworkComponent
{
	/// <summary>
	/// Draws the outline the coast will be built against. Worth leaving on while laying roads out near the water: a
	/// network whose hull comes out in two pieces has a district the rest of the city does not reach, and that is far
	/// easier to see here than in the mesh it would produce.
	/// </summary>
	[Property(Title = "Show Hulls"), Feature("Debug")]
	public bool ShowHulls { get; set; } = true;

	/// <summary>
	/// The silhouette of each connected group of roads, solved alongside the blocks. Derived — rebuilt from scratch on
	/// every solve, like everything else the network holds.
	/// </summary>
	private readonly List<RoadNetworkHull> m_Hulls = [];



	private void ClearCoast()
	{
		m_Hulls.Clear();
	}



	private void DrawCoastGizmos()
	{
		if (!ShowHulls)
			return;

		Gizmo.Draw.Color = Color.Orange;

		foreach (var hull in m_Hulls)
		{
			for (var i = 0; i < hull.Boundary.Count; i++)
				Gizmo.Draw.Line(hull.Boundary[i], hull.Boundary[(i + 1) % hull.Boundary.Count]);
		}
	}
}
