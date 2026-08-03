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



	/// <summary>
	/// How far the hull outline is lifted for drawing. Where it runs round a junction it is the very curve the junction
	/// draws its own rim on, a kerb's height apart, and the two flicker over each other at map scale. Lifting the debug
	/// line clear of the surface is the only thing that makes it readable — it changes nothing about the outline itself.
	/// </summary>
	private const float HullGizmoLift = 48.0f;



	private void DrawCoastGizmos()
	{
		if (!ShowHulls)
			return;

		Gizmo.Draw.Color = Color.Orange;
		Gizmo.Draw.LineThickness = 4.0f;

		var lift = Vector3.Up * HullGizmoLift;

		foreach (var hull in m_Hulls)
		{
			for (var i = 0; i < hull.Boundary.Count; i++)
				Gizmo.Draw.Line(hull.Boundary[i] + lift, hull.Boundary[(i + 1) % hull.Boundary.Count] + lift);
		}
	}
}
