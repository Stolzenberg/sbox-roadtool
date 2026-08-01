using System;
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

	/// <summary>
	/// Where the arm is heading at the cut plane, flattened like <see cref="Direction"/>. A road that curves is pointing
	/// somewhere else by the time it reaches the junction's edge, and it is this heading its corners have to be tangent
	/// to — <see cref="Direction"/> is only the estimate the cut itself was solved from.
	/// </summary>
	public Vector3 CutDirection { get; set; }

	public float TotalHalfWidth => HalfRoadWidth + SidewalkWidth;

	/// <summary>The spline distance the road resumes at on this side — one edge of the gap the road leaves for the junction.</summary>
	public float CutSplineDistance => Forward ? SplineDistance + CutDistance : SplineDistance - CutDistance;
}

/// <summary>
/// A solved intersection: the place where two or more road splines overlap, the arms leaving it, and how far past the
/// block tips those arms end. Purely derived — the solver throws these away and rebuilds them whenever a road moves.
/// </summary>
public sealed class RoadJunction
{
	public List<RoadJunctionArm> Arms { get; } = [];

	public Vector3 Center { get; set; }

	/// <summary>
	/// How far past the tip of the block between two arms both of them end. It is what every corner's fillet radius is
	/// derived from, so it sets the size of the junction rather than the shape of any one corner.
	/// </summary>
	public float CornerSetback { get; set; }

	/// <summary>
	/// Identifies this junction across re-solves so a per-junction corner radius survives dragging a road around. Built
	/// from the participating roads' GameObject ids, which is stable as long as the same roads still meet here.
	/// </summary>
	public string Key { get; set; }



	/// <summary>
	/// The surface height anywhere inside the junction. Every arm brings a plane — its cut frame's position and up
	/// vector, so the road's own surface carried on — and this weights them by inverse square distance to the arm's
	/// opening. That makes the height and the slope come out exactly right where a road meets the junction, and ease
	/// between the arms in the middle, which is what stops a junction between roads at different heights being a flat
	/// lid with a step around it. Arms that are level all describe the same plane, so a flat junction stays flat.
	/// </summary>
	public float SampleHeight(Vector3 _Point)
	{
		if (Arms.Count == 0)
			return _Point.z;

		var weighted = 0.0f;
		var total = 0.0f;

		foreach (var arm in Arms)
		{
			var distance = GetDistanceToOpening(arm, _Point);

			// On an arm's opening the road's own cross-section is the answer and nothing else gets a say — that is the
			// edge the road strip ends on, and the two have to agree on it exactly or there is a step in the surface.
			if (distance < 0.01f)
				return SampleArmPlane(arm, _Point);

			var weight = 1.0f / (distance * distance);

			weighted += SampleArmPlane(arm, _Point) * weight;
			total += weight;
		}

		return weighted / total;
	}



	private static float SampleArmPlane(RoadJunctionArm _Arm, Vector3 _Point)
	{
		var origin = _Arm.CutFrame.Position;
		var up = _Arm.CutFrame.Rotation.Up;

		// A road banked into a wall has no height to read off its surface; take the arm's own level and leave it there.
		if (MathF.Abs(up.z) < 0.001f)
			return origin.z;

		return origin.z - (up.x * (_Point.x - origin.x) + up.y * (_Point.y - origin.y)) / up.z;
	}



	/// <summary>Distance in plan view to the arm's opening — the road-wide edge the road strip ends on, not just its centre.</summary>
	private static float GetDistanceToOpening(RoadJunctionArm _Arm, Vector3 _Point)
	{
		var half = _Arm.Right * _Arm.HalfRoadWidth;

		var from = _Arm.CutFrame.Position - half;
		var to = _Arm.CutFrame.Position + half;

		var edge = new Vector2(to.x - from.x, to.y - from.y);
		var offset = new Vector2(_Point.x - from.x, _Point.y - from.y);

		var lengthSquared = edge.LengthSquared;
		var t = lengthSquared <= 0.0001f ? 0.0f : (Vector2.Dot(offset, edge) / lengthSquared).Clamp(0.0f, 1.0f);

		return (offset - edge * t).Length;
	}
}
