using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// One road leaving a junction. A road that runs straight through contributes two arms — one in each direction — while
/// a road that ends there contributes a single one. <see cref="Direction"/> is flattened to the ground plane because the
/// whole corner construction is a 2D problem; the height comes back in through <see cref="CutFrame"/>.
/// </summary>
public sealed class RoadJunctionArm
{
	public RoadComponent Road { get; init; }
	public Transform[] WorldFrames { get; init; }

	/// <summary>Distance along the road's spline where its centerline meets the junction.</summary>
	public float SplineDistance { get; init; }

	/// <summary>True when this arm runs towards the spline's end, false when it runs back towards its start.</summary>
	public bool Forward { get; init; }

	public Vector3 Origin { get; init; }
	public Vector3 Direction { get; init; }
	public float Angle { get; init; }

	public float HalfRoadWidth { get; init; }
	public float SidewalkWidth { get; init; }
	public float SidewalkHeight { get; init; }
	public float SidewalkBevel { get; init; }

	/// <summary>How far past <see cref="Origin"/> the road resumes. Solved from the corners this arm shares with its neighbours.</summary>
	public float CutDistance { get; set; }

	/// <summary>The road's own centerline frame at the cut plane — the junction's edge is this cross-section, so the two meet flush.</summary>
	public Transform CutFrame { get; set; }

	/// <summary>The cut frame's right vector as seen from the junction: flipped for an arm that runs back down the spline.</summary>
	public Vector3 Right { get; set; }

	public float TotalHalfWidth => HalfRoadWidth + SidewalkWidth;

	/// <summary>The spline distance the road resumes at on this side — one edge of the gap the road leaves for the junction.</summary>
	public float CutSplineDistance => Forward ? SplineDistance + CutDistance : SplineDistance - CutDistance;
}

/// <summary>
/// A solved intersection: the place where two or more road splines overlap, the arms leaving it, and the corner radius
/// its fillets are built with. Purely derived — the solver throws these away and rebuilds them whenever a road moves.
/// </summary>
public sealed class RoadJunction
{
	public List<RoadJunctionArm> Arms { get; } = [];

	public Vector3 Center { get; set; }
	public float CornerRadius { get; set; }

	/// <summary>
	/// Identifies this junction across re-solves so a per-junction corner radius survives dragging a road around. Built
	/// from the participating roads' GameObject ids, which is stable as long as the same roads still meet here.
	/// </summary>
	public string Key { get; set; }
}
