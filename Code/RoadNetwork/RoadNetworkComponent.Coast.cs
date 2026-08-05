using System;
using System.Collections.Generic;
using System.Linq;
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

	/// <summary>
	/// Some of the road network is not clear of the beach: either past the shoreline outright, or standing in the band
	/// the profile needs to climb through. The ground behind the beach is the ring between the two, and a road in the
	/// way of it leaves that ring nowhere to close.
	/// </summary>
	RoadsTooCloseToShore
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
	/// Note this is the middle of the transition, not the water's edge: the profile runs from <see cref="SeaWidth"/>
	/// outside it to <see cref="BeachWidth"/> inside, and the sea ends wherever that crosses <see cref="WaterLevel"/>.
	/// The debug view draws that crossing in blue, which is the line to drag against.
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

	/// <summary>Height of the water surface. The sea is a plane over the whole map, so this is a single number.</summary>
	[Property(Title = "Water Level"), Feature("Coast"), Group("Profile")]
	public float WaterLevel { get; set { field = value; m_IsDirty = true; } } = -512.0f;

	/// <summary>How far inland of the shoreline the ground has finished climbing to the level the roads sit at.</summary>
	[Property(Title = "Beach Width"), Feature("Coast"), Group("Profile"), Range(100.0f, 20000.0f)]
	public float BeachWidth { get; set { field = value; m_IsDirty = true; } } = 2500.0f;

	/// <summary>How far seaward of it the ground has finished dropping to the bed.</summary>
	[Property(Title = "Sea Width"), Feature("Coast"), Group("Profile"), Range(100.0f, 20000.0f)]
	public float SeaWidth { get; set { field = value; m_IsDirty = true; } } = 2500.0f;

	[Property(Title = "Seabed Depth"), Feature("Coast"), Group("Profile"), Range(50.0f, 5000.0f)]
	public float SeabedDepth { get; set { field = value; m_IsDirty = true; } } = 600.0f;

	/// <summary>
	/// The shape of the descent across the band, 0 at the seaward end and 1 at the landward one. This is the dial the
	/// beach is actually shaped with — the waterline lands wherever this crosses the water level, so a curve that leaves
	/// the land slowly gives a wide flat beach and one that drops away gives a bank.
	/// </summary>
	[Property(Title = "Shore Curve"), Feature("Coast"), Group("Profile")]
	public Curve ShoreCurve { get; set { field = value; m_IsDirty = true; } } = RoadCoastProfile.CreateDefaultShoreCurve();

	/// <summary>How many rings the descent is stepped through. More eases the curve; one gives a flat wedge.</summary>
	[Property(Title = "Profile Steps"), Feature("Coast"), Group("Mesh"), Range(1, 32)]
	public int CoastProfileSteps { get; set; } = 8;

	/// <summary>How far past the foot of the slope the sea bed carries on, so it runs out under the water instead of ending in a rim.</summary>
	[Property(Title = "Sea Extent"), Feature("Coast"), Group("Mesh"), Range(1000.0f, 100000.0f)]
	public float CoastSeaExtent { get; set; } = 20000.0f;

	/// <summary>The coast's resolution along its length: the shoreline is resampled so no edge is longer than this.</summary>
	[Property(Title = "Edge Length"), Feature("Coast"), Group("Mesh"), Range(100.0f, 10000.0f)]
	public float CoastEdgeLength { get; set; } = 1500.0f;

	/// <summary>
	/// How far the road network's outline may be squared off before it is cut into the ground as a hole. A hull arrives
	/// with a point every few dozen units, and ear clipping cannot afford them — but every unit here is a unit the
	/// ground can miss the kerb by, so it wants to stay well under a pavement's width.
	/// </summary>
	[Property(Title = "Hull Tolerance"), Feature("Coast"), Group("Mesh"), Range(1.0f, 500.0f)]
	public float CoastHullTolerance { get; set; } = 40.0f;

	/// <summary>
	/// Hard ceiling on how many points a hull is cut into the ground with. The tolerance says how much shape may be
	/// lost, this says how much the build can afford — ear clipping is cubic in the count, so a city the tolerance
	/// cannot thin out has to be capped anyway or the editor stops for a minute.
	/// </summary>
	[Property(Title = "Max Hull Points"), Feature("Coast"), Group("Mesh"), Range(32, 4000)]
	public int CoastMaxHullPoints { get; set; } = 1200;

	/// <summary>How far above the water the sand gives way to grass.</summary>
	[Property(Title = "Sand Height"), Feature("Coast"), Group("Materials"), Range(0.0f, 5000.0f)]
	public float CoastSandHeight { get; set; } = 300.0f;

	[Property(Title = "Seabed"), Feature("Coast"), Group("Materials")]
	public Material SeabedMaterial { get; set; }

	[Property(Title = "Sand"), Feature("Coast"), Group("Materials")]
	public Material SandMaterial { get; set; }

	[Property(Title = "Grass"), Feature("Coast"), Group("Materials")]
	public Material CoastGrassMaterial { get; set; }

	[Property(Title = "Texture Repeat"), Feature("Coast"), Group("Materials")]
	public float CoastTextureRepeat { get; set { field = value.Clamp(1.0f, 100000.0f); } } = 500.0f;

	/// <summary>Why the last build produced nothing, if it did. Set by the button, not by the solve.</summary>
	[Property(Title = "Mesh State"), ReadOnly, Feature("Coast"), Group("Mesh")]
	public CoastMeshState MeshState { get; private set; } = CoastMeshState.Ok;

	/// <summary>
	/// Draws the outline the coast is built against. Worth leaving on while laying roads out near the water: a network
	/// whose hull comes out in two pieces has a district the rest of the city does not reach, and that is far easier to
	/// see here than in the mesh it would produce.
	/// </summary>
	[Property(Title = "Show Hulls"), Feature("Debug")]
	public bool ShowHulls { get; set; } = true;

	/// <summary>
	/// Draws the shore profile as a comb of cross-sections with the waterline threaded through them. It is the only way
	/// to see what the shore curve is doing before there is a mesh to look at, and it stays useful afterwards for
	/// checking the beach against a water plane without walking down to it.
	/// </summary>
	[Property(Title = "Show Profile"), Feature("Debug")]
	public bool ShowProfile { get; set; } = true;

	/// <summary>
	/// Draws the thinned road outlines the last build cut the ground around, with a marker wherever one crosses itself.
	/// That crossing is the usual reason a coast refuses to build, and it is almost always two roads passing over each
	/// other: they form no junction, so nothing squares their kerbs off, but from above they still overlap.
	/// </summary>
	[Property(Title = "Show Holes"), Feature("Debug")]
	public bool ShowHoles { get; set; } = false;

	/// <summary>
	/// How far the hull outline is lifted for drawing. Where it runs round a junction it is the very curve the junction
	/// draws its own rim on, a kerb's height apart, and the two flicker over each other at map scale. Lifting the debug
	/// line clear of the surface is the only thing that makes it readable — it changes nothing about the outline itself.
	/// </summary>
	private const string CoastTag = "road_coast";

	private const float HullGizmoLift = 48.0f;

	/// <summary>Drawn above the hull outline, so the thinned shape and the trace it came from can be told apart.</summary>
	private const float HoleGizmoLift = 96.0f;

	private const float CrossingGizmoRadius = 150.0f;

	/// <summary>Enough crossings to see the pattern without spending the frame on a badly broken outline.</summary>
	private const int MaxDrawnCrossings = 32;

	/// <summary>How far apart the drawn cross-sections are along the shore. Fine enough to read a bay, coarse enough to see through.</summary>
	private const float ProfileGizmoSpacing = 2000.0f;

	/// <summary>Steps each drawn cross-section is sampled at. Only the picture — the mesh has its own resolution.</summary>
	private const int ProfileGizmoSteps = 16;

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

	/// <summary>
	/// The hull outlines as the last build attempt actually used them — thinned out, not the raw traces. Kept after the
	/// attempt so <see cref="DrawHoleGizmos"/> can show what was fed in, which is the only way to make sense of a
	/// failure on a shape the size of a city.
	/// </summary>
	private readonly List<List<Vector3>> m_Holes = [];

	/// <summary>Places where one of those outlines crosses itself. Each one is a reason the ground cannot be cut around it.</summary>
	private readonly List<Vector3> m_HoleCrossings = [];

	/// <summary>How the ground falls from the city to the sea bed. Rebuilt with the outline, since it is fitted to the roads.</summary>
	private RoadCoastProfile m_Profile;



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
		{
			m_CoastOutline.Clear();
			return;
		}

		m_Profile = BuildProfile();
	}



	private RoadCoastProfile BuildProfile()
	{
		return new RoadCoastProfile
		{
			Land = SolveLandPlane(),
			WaterLevel = WaterLevel,
			BeachWidth = BeachWidth,
			SeaWidth = SeaWidth,
			SeabedDepth = SeabedDepth,
			Shore = ShoreCurve
		};
	}



	/// <summary>
	/// The height the land settles at, fitted through the roads' own outline so the coast carries whatever tilt the city
	/// has out to the beach with it.
	/// Fitted to the largest hull rather than to all of them at once: the perimeter weighting the fit uses assumes one
	/// closed loop, and running two districts through it together would hand the pair of points where one ends and the
	/// next begins a weight the size of the gap between them. Outlying groups follow the main city's level, which is the
	/// same thing a single hull would have given them.
	/// </summary>
	private RoadBlockPlane SolveLandPlane()
	{
		var largest = default(RoadNetworkHull);

		foreach (var hull in m_Hulls)
		{
			if (largest is null || hull.Area > largest.Area)
				largest = hull;
		}

		if (largest is null)
			return RoadBlockPlane.Horizontal(WaterLevel);

		var average = RoadBlockPlane.GetWeightedAverageHeight(largest.Boundary);

		return RoadBlockPlane.TryFit(largest.Boundary, out var fitted) ? fitted : RoadBlockPlane.Horizontal(average);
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
				// Measured rather than just tested for being inside: a road can sit well within the shoreline and still
				// be standing in the beach. Caught here it names itself; left to the mesh it turns up much later as a
				// hole that will not bridge, which says nothing about why.
				if (PolygonUtility.GetSignedDistance(_Outline, point) < BeachWidth)
					return CoastOutlineState.RoadsTooCloseToShore;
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



	/// <summary>
	/// Lays the ground between the roads and the water. On a button rather than on the solve, unlike the blocks: this is
	/// one mesh over the whole map, and rebuilding it on every frame of a road drag would stall the editor. The outline
	/// and profile gizmos stay live, so the shape is still authored interactively — only the baking waits to be asked.
	/// </summary>
	[Button("Build Coast"), Feature("Coast"), Group("Mesh")]
	private void BuildCoastMesh()
	{
		if (!Scene.IsValid() || !Scene.IsEditor)
			return;

		// The button can be pressed before the editor's own tick has caught the change that prompted it.
		Rebuild();

		if (!HasCoast)
		{
			Log.Warning("RoadTool: the coast feature is off, so there is nothing to build.");
			return;
		}

		if (OutlineState != CoastOutlineState.Ok)
		{
			Log.Warning($"RoadTool: the shoreline cannot be used ({OutlineState}).");
			return;
		}

		var existing = GetCoastComponent();

		if (existing.IsValid() && existing.IsLocked)
		{
			Log.Warning("RoadTool: the coast is locked, so it was left as it is.");
			return;
		}

		if (!TryPrepareHoles(out var holeState))
		{
			MeshState = holeState;

			Log.Warning($"RoadTool: the coast could not be built ({holeState}). {DescribeHoles()} Turn on Show Holes under Debug to see them.");
			return;
		}

		var origin = new Transform(GetCoastOrigin(), Rotation.Identity);
		var mesh = RoadCoastMesh.Build(BuildCoastSettings(), origin, m_HoleCrossings, out var state);

		MeshState = state;

		if (mesh is null)
		{
			Log.Warning($"RoadTool: the coast could not be built ({state}). {DescribeHoles()}");
			return;
		}

		var component = existing.IsValid() ? existing : CreateCoastObject();

		foreach (var child in component.GameObject.Children.ToList())
			child.Destroy();

		component.GameObject.WorldPosition = origin.Position;
		component.GameObject.WorldRotation = Rotation.Identity;

		var surface = new GameObject(component.GameObject, true, "Surface");

		var meshComponent = surface.AddComponent<MeshComponent>();
		meshComponent.Mesh = mesh;
		meshComponent.SmoothingAngle = 40.0f;
	}



	[Button("Clear Coast"), Feature("Coast"), Group("Mesh")]
	private void ClearCoastMesh()
	{
		if (!Scene.IsValid() || !Scene.IsEditor)
			return;

		foreach (var child in GameObject.Children.Where(child => child.Tags.Has(CoastTag)).ToList())
			child.Destroy();

		MeshState = CoastMeshState.Ok;
	}



	/// <summary>
	/// Thins each road network outline down to something the ground can be cut around, and checks it is a shape that
	/// can be cut at all. Kept apart from the meshing so the outlines survive a failure — when one of them is the reason
	/// nothing was built, being able to draw it is the difference between a name for the problem and a look at it.
	/// Every hull is prepared even after one has failed, so the drawing shows all of them rather than up to the first.
	/// </summary>
	private bool TryPrepareHoles(out CoastMeshState _State)
	{
		m_Holes.Clear();
		m_HoleCrossings.Clear();

		_State = CoastMeshState.Ok;

		foreach (var hull in m_Hulls)
		{
			var hole = PolygonUtility.Simplify(hull.Boundary, CoastHullTolerance, CoastMaxHullPoints);

			m_Holes.Add(hole);

			if (hole.Count > CoastMaxHullPoints)
			{
				_State = CoastMeshState.HullTooComplex;
				continue;
			}

			var crossings = PolygonUtility.FindCrossings(hole, MaxDrawnCrossings);

			if (crossings.Count == 0)
				continue;

			m_HoleCrossings.AddRange(crossings);

			_State = CoastMeshState.HullNotSimple;
		}

		return _State == CoastMeshState.Ok;
	}



	private string DescribeHoles()
	{
		var points = 0;

		foreach (var hole in m_Holes)
			points += hole.Count;

		return $"{m_Holes.Count} outline(s), {points} point(s) after thinning, {m_HoleCrossings.Count} self-crossing(s).";
	}



	private RoadCoastSettings BuildCoastSettings()
	{
		var fallback = Material.Load("materials/dev/reflectivity_50.vmat");

		return new RoadCoastSettings
		{
			Profile = m_Profile,
			Outline = m_CoastOutline,
			Holes = m_Holes,
			ProfileSteps = CoastProfileSteps,
			SeaExtent = CoastSeaExtent,
			EdgeLength = CoastEdgeLength,
			SandHeight = CoastSandHeight,
			SeabedMaterial = SeabedMaterial ?? fallback,
			SandMaterial = SandMaterial ?? fallback,
			GrassMaterial = CoastGrassMaterial ?? BlockMaterial ?? fallback,
			TextureRepeat = CoastTextureRepeat
		};
	}



	/// <summary>
	/// The coast object's place in the world. The mesh spans the whole map, so this only decides how far its vertices
	/// are from their own origin — the outline's middle keeps them smallest, which is what float precision wants.
	/// </summary>
	private Vector3 GetCoastOrigin()
	{
		var sum = Vector3.Zero;

		foreach (var point in m_CoastOutline)
			sum += point;

		return m_CoastOutline.Count > 0 ? sum / m_CoastOutline.Count : Vector3.Zero;
	}



	private RoadCoastComponent GetCoastComponent()
	{
		foreach (var child in GameObject.Children)
		{
			if (!child.Tags.Has(CoastTag))
				continue;

			var component = child.Components.Get<RoadCoastComponent>();

			if (component.IsValid())
				return component;
		}

		return null;
	}



	private RoadCoastComponent CreateCoastObject()
	{
		var go = new GameObject(GameObject, true, "Coast");
		go.Tags.Add(CoastTag);

		return go.AddComponent<RoadCoastComponent>();
	}



	/// <summary>
	/// Drops what the solve worked out. The baked surface is deliberately left where it is — it was asked for by hand,
	/// so it is an authored thing now and not a cache to be thrown away when the component sleeps.
	/// </summary>
	private void ClearCoast()
	{
		m_Hulls.Clear();
		m_CoastOutline.Clear();
		m_Holes.Clear();
		m_HoleCrossings.Clear();

		m_Profile = default;
		OutlineState = CoastOutlineState.Ok;
	}



	private void DrawCoastGizmos()
	{
		DrawHullGizmos();
		DrawCoastOutlineGizmos();
		DrawProfileGizmos();
		DrawHoleGizmos();
	}



	/// <summary>
	/// The outlines the last build cut the ground around, lifted clear of the roads, with a sphere on every place one
	/// crosses itself. Nothing is drawn until a build has been attempted — there is nothing to say about holes that have
	/// not been prepared.
	/// </summary>
	private void DrawHoleGizmos()
	{
		if (!ShowHoles || m_Holes.Count == 0)
			return;

		var lift = Vector3.Up * HoleGizmoLift;

		Gizmo.Draw.Color = Color.Magenta;
		Gizmo.Draw.LineThickness = 3.0f;

		foreach (var hole in m_Holes)
		{
			for (var i = 0; i < hole.Count; i++)
				Gizmo.Draw.Line(hole[i] + lift, hole[(i + 1) % hole.Count] + lift);
		}

		Gizmo.Draw.Color = Color.Red;

		foreach (var crossing in m_HoleCrossings)
			Gizmo.Draw.SolidSphere(crossing + lift, CrossingGizmoRadius);
	}



	/// <summary>
	/// Walks the shoreline dropping a cross-section every <see cref="ProfileGizmoSpacing"/>, and threads the points where
	/// those sections pass through the water into a loop — that loop is where the sand will meet the sea.
	/// </summary>
	private void DrawProfileGizmos()
	{
		if (!ShowProfile || OutlineState != CoastOutlineState.Ok || m_CoastOutline.Count < 3)
			return;

		var waterline = new List<Vector3>();

		Gizmo.Draw.LineThickness = 2.0f;

		for (var i = 0; i < m_CoastOutline.Count; i++)
		{
			var from = m_CoastOutline[i];
			var to = m_CoastOutline[(i + 1) % m_CoastOutline.Count];

			var edge = new Vector2(to.x - from.x, to.y - from.y);
			var length = edge.Length;

			if (length < 0.0001f)
				continue;

			var direction = edge / length;

			// The outline is counter-clockwise, so the left of every edge is the landward side.
			var inward = new Vector2(-direction.y, direction.x);

			var sections = Math.Max(1, (int)(length / ProfileGizmoSpacing));

			for (var section = 0; section < sections; section++)
				DrawProfileSection(Vector3.Lerp(from, to, (section + 0.5f) / sections), inward, waterline);
		}

		if (waterline.Count < 2)
			return;

		Gizmo.Draw.Color = Color.Blue;

		for (var i = 0; i < waterline.Count; i++)
			Gizmo.Draw.Line(waterline[i], waterline[(i + 1) % waterline.Count]);
	}



	private void DrawProfileSection(Vector3 _Shore, Vector2 _Inward, List<Vector3> _Waterline)
	{
		var inward = new Vector3(_Inward.x, _Inward.y, 0.0f);
		var previous = Vector3.Zero;
		var hasPrevious = false;
		var hasCrossed = false;

		Gizmo.Draw.Color = Color.Yellow;

		for (var step = 0; step <= ProfileGizmoSteps; step++)
		{
			var inland = MathX.Lerp(-SeaWidth, BeachWidth, (float)step / ProfileGizmoSteps);

			var point = _Shore + inward * inland;
			point = point.WithZ(m_Profile.SampleHeight(point, inland));

			if (hasPrevious)
			{
				Gizmo.Draw.Line(previous, point);

				// The first time the section passes through the surface is the waterline. Later crossings would be a
				// curve that climbs back out of the sea, which is a shape to notice rather than to thread a loop through.
				if (!hasCrossed && previous.z < WaterLevel != point.z < WaterLevel)
				{
					_Waterline.Add(Vector3.Lerp(previous, point, (WaterLevel - previous.z) / (point.z - previous.z)));
					hasCrossed = true;
				}
			}

			previous = point;
			hasPrevious = true;
		}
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
