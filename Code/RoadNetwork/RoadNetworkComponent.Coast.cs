using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>Why a shoreline cannot be used. Anything but <see cref="Ok"/> leaves the coast unbuilt.</summary>
public enum CoastOutlineState
{
	Ok,

	/// <summary>Fewer than three corners — that is a line, not a shore.</summary>
	TooFewCorners,

	/// <summary>The outline crosses itself, so there is no inside to put the city in.</summary>
	SelfIntersecting,

	/// <summary>Some of the road network lies on the seaward side of the shoreline.</summary>
	RoadsOutside
}

public sealed partial class RoadNetworkComponent
{
	/// <summary>
	/// Fills the ground between the roads and the water: the part of the map the blocks cannot reach, because out here
	/// the roads no longer close up into faces. The shoreline is the one thing that has to be drawn by hand — the outer
	/// face of a road network is unbounded, so nothing in the scene says where the map should stop.
	/// </summary>
	[Property, FeatureEnabled("Coast", Icon = "waves", Tint = EditorTint.Blue)]
	public bool HasCoast { get; set { field = value; m_IsDirty = true; } } = false;

	/// <summary>
	/// The shoreline, as a closed loop of corners dragged in the viewport. Held in world space, like the junctions and
	/// blocks it has to line up with, rather than in this object's space — the network is a reading of where the roads
	/// lie, and moving the component that reports it should not move the map.
	/// Wound counter-clockwise; one that comes out the other way round is turned when it is read, so nobody has to think
	/// about which direction they dragged the corners in.
	/// </summary>
	[Property(Title = "Outline"), Feature("Coast")]
	public List<Vector3> CoastOutline { get; set { field = value; m_IsDirty = true; } } = [];

	/// <summary>Corner marker size. The map spans tens of thousands of units, so a default-sized handle vanishes.</summary>
	[Property(Title = "Handle Size"), Feature("Coast"), Range(16.0f, 2000.0f)]
	public float CoastHandleRadius { get; set; } = 200.0f;

	/// <summary>How far beyond the outermost roads <see cref="FitCoastToNetwork"/> puts the shore.</summary>
	[Property(Title = "Fit Margin"), Feature("Coast"), Range(0.0f, 50000.0f)]
	public float CoastFitMargin { get; set { field = value; m_IsDirty = true; } } = 6000.0f;

	/// <summary>Why the shoreline is unusable, if it is. Watched here rather than logged: a solve runs on every frame of a road drag.</summary>
	[Property(Title = "Outline State"), ReadOnly, Feature("Coast")]
	public CoastOutlineState OutlineState { get; private set; } = CoastOutlineState.Ok;

	/// <summary>
	/// Draws the outline the coast is built against. Worth leaving on while laying roads out near the water: a network
	/// whose hull comes out in two pieces has a district the rest of the city does not reach, and that is far easier to
	/// see here than in the mesh it would produce.
	/// </summary>
	[Property(Title = "Show Hulls"), Feature("Debug")]
	public bool ShowHulls { get; set; } = true;

	/// <summary>
	/// How far the hull outline is lifted for drawing. Where it runs round a junction it is the very curve the junction
	/// draws its own rim on, a kerb's height apart, and the two flicker over each other at map scale. Lifting the debug
	/// line clear of the surface is the only thing that makes it readable — it changes nothing about the outline itself.
	/// </summary>
	private const float HullGizmoLift = 48.0f;

	/// <summary>
	/// The silhouette of each connected group of roads, solved alongside the blocks. Derived — rebuilt from scratch on
	/// every solve, like everything else the network holds.
	/// </summary>
	private readonly List<RoadNetworkHull> m_Hulls = [];

	/// <summary>
	/// The shoreline as the rest of the tool wants it: counter-clockwise, whatever order the corners were dragged in.
	/// Empty whenever <see cref="OutlineState"/> is anything but Ok, so there is one thing to test rather than two.
	/// </summary>
	private readonly List<Vector3> m_CoastOutline = [];



	private void BuildCoast()
	{
		m_CoastOutline.Clear();

		if (!HasCoast)
		{
			OutlineState = CoastOutlineState.Ok;
			return;
		}

		OutlineState = SolveCoastOutline(m_CoastOutline);

		if (OutlineState != CoastOutlineState.Ok)
			m_CoastOutline.Clear();
	}



	/// <summary>
	/// Checks the authored shoreline and writes the usable form of it into <paramref name="_Outline"/>. The city has to
	/// end up on the landward side of it in one piece: the coast is the ring between the two, and a road reaching past
	/// the shore would leave that ring with nowhere to close.
	/// </summary>
	private CoastOutlineState SolveCoastOutline(List<Vector3> _Outline)
	{
		if (CoastOutline is null || CoastOutline.Count < 3)
			return CoastOutlineState.TooFewCorners;

		if (!PolygonUtility.IsSimple(CoastOutline))
			return CoastOutlineState.SelfIntersecting;

		_Outline.AddRange(CoastOutline);

		if (!PolygonUtility.IsCounterClockwise(_Outline))
			_Outline.Reverse();

		foreach (var hull in m_Hulls)
		{
			foreach (var point in hull.Boundary)
			{
				if (!PolygonUtility.ContainsPoint(_Outline, point))
					return CoastOutlineState.RoadsOutside;
			}
		}

		return CoastOutlineState.Ok;
	}



	/// <summary>
	/// Lays a rectangle around everything the roads occupy, <see cref="CoastFitMargin"/> clear of the outermost of them.
	/// A starting point rather than an answer — the corners are there to be dragged into a shape with a bay in it — but
	/// it is a valid shoreline on the first press, which is the point.
	/// </summary>
	[Button("Fit To Network"), Feature("Coast")]
	private void FitCoastToNetwork()
	{
		var bounds = new BBox();
		var height = 0.0f;
		var count = 0;

		foreach (var hull in m_Hulls)
		{
			foreach (var point in hull.Boundary)
			{
				bounds = count == 0 ? new BBox(point) : bounds.AddPoint(point);
				height += point.z;
				count++;
			}
		}

		if (count == 0)
		{
			Log.Warning("RoadTool: no road network to fit a shoreline around.");
			return;
		}

		bounds = bounds.Grow(CoastFitMargin);

		// Level with the roads it surrounds. The shore's own height comes from the water once there is a profile on it;
		// until then this is what keeps the outline visible next to the network instead of buried under it.
		var z = height / count;

		CoastOutline =
		[
			new Vector3(bounds.Mins.x, bounds.Mins.y, z),
			new Vector3(bounds.Maxs.x, bounds.Mins.y, z),
			new Vector3(bounds.Maxs.x, bounds.Maxs.y, z),
			new Vector3(bounds.Mins.x, bounds.Maxs.y, z)
		];
	}



	private void ClearCoast()
	{
		m_Hulls.Clear();
		m_CoastOutline.Clear();

		OutlineState = CoastOutlineState.Ok;
	}



	private void DrawCoastGizmos()
	{
		DrawHullGizmos();
		DrawCoastOutlineGizmos();
	}



	private void DrawHullGizmos()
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



	private void DrawCoastOutlineGizmos()
	{
		if (!HasCoast || CoastOutline is null || CoastOutline.Count == 0)
			return;

		Gizmo.Draw.Color = OutlineState == CoastOutlineState.Ok ? Color.Cyan : Color.Red;
		Gizmo.Draw.LineThickness = 4.0f;

		for (var i = 0; i < CoastOutline.Count; i++)
			Gizmo.Draw.Line(CoastOutline[i], CoastOutline[(i + 1) % CoastOutline.Count]);

		for (var i = 0; i < CoastOutline.Count; i++)
		{
			var handle = $"coast_corner_{i}";

			// Scope translated to the corner, control anchored at zero and read back as a delta: the absolute-position
			// form of Gizmo.Control.Position does not produce handles.
			using (Gizmo.Scope(handle, CoastOutline[i]))
			{
				Gizmo.Draw.Color = Color.Cyan;
				Gizmo.Draw.SolidSphere(Vector3.Zero, CoastHandleRadius);
				Gizmo.Hitbox.Sphere(new Sphere(Vector3.Zero, CoastHandleRadius));

				if (!Gizmo.Control.Position(handle, Vector3.Zero, out var delta))
					continue;

				// Dragged in plan only: the shore's height is the profile's business, not something to nudge by hand.
				CoastOutline[i] += delta.WithZ(0.0f);

				m_IsDirty = true;
			}
		}
	}
}
