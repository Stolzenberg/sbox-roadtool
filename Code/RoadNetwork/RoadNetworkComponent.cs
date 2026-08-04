using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// Turns overlapping road splines into intersections. Drag two roads across each other and the junction appears where
/// they meet: both roads stop at its edge and this builds the surface in between. There is nothing to place — a scene
/// has one of these and it watches every road in it.
/// </summary>
[Icon("hub")]
public sealed partial class RoadNetworkComponent : Component, Component.ExecuteInEditor
{
	private const string JunctionTag = "road_junction";

	/// <summary>Roads that cross in plan view but sit further apart than this in Z pass over each other — that's a bridge, not a junction.</summary>
	[Property(Title = "Height Tolerance"), Feature("General", Icon = "hub", Tint = EditorTint.Green), Range(10.0f, 2000.0f)]
	public float HeightTolerance { get; set { field = value; m_IsDirty = true; } } = 200.0f;

	/// <summary>How much slack a road end gets on top of the other road's paved width before the two connect.</summary>
	[Property(Title = "Connect Tolerance"), Feature("General"), Range(0.0f, 1000.0f)]
	public float ConnectTolerance { get; set { field = value; m_IsDirty = true; } } = 150.0f;

	/// <summary>
	/// How far past the tip of the block between two arms both of them end, which is what every corner's fillet radius
	/// is derived from — a square corner comes out as a quarter circle of this, a sharp one as a smaller nose.
	/// 0 derives it per junction from the narrowest pavement meeting there.
	/// </summary>
	[Property(Title = "Corner Setback"), Feature("General"), Range(0.0f, 2000.0f)]
	public float CornerSetback { get; set { field = value; m_IsDirty = true; } } = 0.0f;

	/// <summary>Leave empty to take each junction's material from the roads that meet there.</summary>
	[Property(Title = "Material"), Feature("Road", Icon = "fork_left", Tint = EditorTint.Green)]
	public Material RoadMaterial { get; set { field = value; m_IsDirty = true; } }

	/// <summary>0 takes the repeat from the roads that meet here, which is the only way the texture lines up across the seam.</summary>
	[Property(Title = "Texture Repeat"), Feature("Road")]
	public float RoadTextureRepeat { get; set { field = value.Clamp(0.0f, 100000.0f); m_IsDirty = true; } } = 0.0f;

	[Property(Title = "Material"), Feature("Sidewalk", Icon = "directions_walk", Tint = EditorTint.Blue)]
	public Material SidewalkMaterial { get; set { field = value; m_IsDirty = true; } }

	/// <summary>0 takes the repeat from the roads that meet here.</summary>
	[Property(Title = "Texture Repeat"), Feature("Sidewalk")]
	public float SidewalkTextureRepeat { get; set { field = value.Clamp(0.0f, 100000.0f); m_IsDirty = true; } } = 0.0f;

	[Property, Feature("Debug", Icon = "bug_report", Tint = EditorTint.Red)]
	public bool ShowGizmos { get; set; } = true;

	private readonly Dictionary<RoadComponent, RoadJunctionState> m_RoadStates = [];
	private readonly List<RoadJunction> m_Junctions = [];

	private bool m_IsDirty = true;



	/// <summary>
	/// The network for a scene, created on demand. Roads call this when they wake up so a scene never sits there with
	/// overlapping splines and no junctions because nobody remembered to add the component.
	/// </summary>
	public static RoadNetworkComponent Ensure(Scene _Scene)
	{
		if (!_Scene.IsValid())
			return null;

		var existing = _Scene.GetAll<RoadNetworkComponent>().FirstOrDefault();

		if (existing.IsValid())
			return existing;

		var go = _Scene.CreateObject();
		go.Name = "Road Network";

		return go.AddComponent<RoadNetworkComponent>();
	}



	public static void Invalidate(Scene _Scene)
	{
		if (!_Scene.IsValid())
			return;

		foreach (var network in _Scene.GetAll<RoadNetworkComponent>())
			network.m_IsDirty = true;
	}



	protected override void OnEnabled()
	{
		m_IsDirty = true;
	}



	protected override void OnDisabled()
	{
		ClearJunctions();
		ClearBlocks();
		ClearCoast();
		ClearRoadGaps();
	}



	protected override void OnValidate()
	{
		m_IsDirty = true;
	}



	protected override void OnUpdate()
	{
		if (SandboxUtility.IsInPlayMode || !Scene.IsValid())
			return;

		if (!m_IsDirty && !HasAnyRoadChanged())
			return;

		m_IsDirty = false;

		Rebuild();
	}



	protected override void DrawGizmos()
	{
		if (!ShowGizmos || !Gizmo.IsSelected)
			return;

		// The solved junctions are world positions, so the component's own transform has to be pushed out of the way.
		using (Gizmo.Scope("road_network", new Transform(Vector3.Zero, Rotation.Identity)))
		{
			Gizmo.Draw.LineThickness = 2.0f;

			foreach (var junction in m_Junctions)
			{
				var rim = RoadJunctionMesh.BuildRim(junction);

				Gizmo.Draw.Color = Color.Cyan;

				for (var i = 0; i < rim.Count; i++)
					Gizmo.Draw.Line(rim[i].Outer, rim[(i + 1) % rim.Count].Outer);

				Gizmo.Draw.Color = Color.Yellow;

				foreach (var arm in junction.Arms)
					Gizmo.Draw.Arrow(arm.CutFrame.Position, arm.CutFrame.Position + arm.Direction * 150.0f);
			}

			DrawBlockGizmos();
			DrawCoastGizmos();
		}
	}



	/// <summary>
	/// True when any road appeared, vanished or moved since the last solve. This is the whole live-update mechanism:
	/// comparing a handful of values per road every frame is cheap, and it catches changes no dirty flag would — the
	/// road's GameObject being dragged, for one, which never touches its spline.
	/// </summary>
	private bool HasAnyRoadChanged()
	{
		var count = 0;

		foreach (var road in Scene.GetAll<RoadComponent>())
		{
			if (!road.IsValid() || !road.Active)
				continue;

			count++;

			if (!m_RoadStates.TryGetValue(road, out var previous) || !previous.Equals(road.JunctionState))
				return true;
		}

		return count != m_RoadStates.Count;
	}



	private void Rebuild()
	{
		var settings = new RoadJunctionSettings
		{
			HeightTolerance = HeightTolerance,
			ConnectTolerance = ConnectTolerance,
			CornerSetback = CornerSetback
		};

		m_Junctions.Clear();
		m_Junctions.AddRange(RoadJunctionSolver.Solve(Scene, settings));

		var objects = MatchJunctionObjects();

		ApplyCornerSetbackOverrides(objects);
		ApplyRoadGaps();
		BuildJunctionObjects(objects);

		// Blocks are the faces between the solved junctions, so they can only be worked out once those are final.
		BuildBlocks();

		// The coast is checked against the hulls the block pass leaves behind, so it comes after it.
		BuildCoast();

		CaptureRoadStates();
	}



	private void CaptureRoadStates()
	{
		m_RoadStates.Clear();

		foreach (var road in Scene.GetAll<RoadComponent>())
		{
			if (road.IsValid() && road.Active)
				m_RoadStates[road] = road.JunctionState;
		}
	}



	/// <summary>
	/// Pairs each solved junction with the object that represented it last time, and destroys the objects nothing
	/// matched — those are junctions that have been pulled apart.
	/// </summary>
	private Dictionary<RoadJunction, RoadJunctionComponent> MatchJunctionObjects()
	{
		var existing = GameObject.Children
			.Where(child => child.Tags.Has(JunctionTag))
			.Select(child => child.Components.Get<RoadJunctionComponent>())
			.Where(component => component.IsValid())
			.ToList();

		var matched = new Dictionary<RoadJunction, RoadJunctionComponent>();

		foreach (var junction in m_Junctions)
		{
			var match = existing.FirstOrDefault(component => component.JunctionKey == junction.Key && !matched.ContainsValue(component));

			if (match.IsValid())
				matched[junction] = match;
		}

		foreach (var component in existing)
		{
			if (!matched.ContainsValue(component))
				component.GameObject.Destroy();
		}

		return matched;
	}



	private void ApplyCornerSetbackOverrides(Dictionary<RoadJunction, RoadJunctionComponent> _Objects)
	{
		foreach (var junction in m_Junctions)
		{
			if (!_Objects.TryGetValue(junction, out var component) || component.CornerSetbackOverride <= 0.0f)
				continue;

			junction.CornerSetback = component.CornerSetbackOverride;

			RoadJunctionSolver.Finalise(junction);
		}
	}



	/// <summary>
	/// Hands every road the stretches its surfaces have to skip. Roads with no junction on them are included with an
	/// empty list, which is what puts a road back together after its intersection is dragged away.
	/// </summary>
	private void ApplyRoadGaps()
	{
		var gaps = new Dictionary<RoadComponent, List<RoadJunctionGap>>();

		foreach (var junction in m_Junctions)
		{
			foreach (var group in junction.Arms.GroupBy(arm => arm.Road))
			{
				var road = group.Key;

				if (!road.IsValid())
					continue;

				var backward = group.FirstOrDefault(arm => !arm.Forward);
				var forward = group.FirstOrDefault(arm => arm.Forward);

				var gap = new RoadJunctionGap
				{
					From = backward is null ? 0.0f : backward.CutSplineDistance,
					To = forward is null ? road.Spline.Length : forward.CutSplineDistance
				};

				if (!gaps.TryGetValue(road, out var list))
				{
					list = [];
					gaps[road] = list;
				}

				list.Add(gap);
			}
		}

		foreach (var road in Scene.GetAll<RoadComponent>())
		{
			if (!road.IsValid() || !road.Active)
				continue;

			road.SetJunctionGaps(gaps.TryGetValue(road, out var list) ? MergeGaps(list) : []);
		}
	}



	/// <summary>Sorts the gaps and folds overlapping ones together, so a road never sees two claims on the same stretch.</summary>
	private static List<RoadJunctionGap> MergeGaps(List<RoadJunctionGap> _Gaps)
	{
		var sorted = _Gaps.OrderBy(gap => gap.From).ToList();
		var merged = new List<RoadJunctionGap>();

		foreach (var gap in sorted)
		{
			if (merged.Count > 0 && gap.From <= merged[^1].To)
			{
				merged[^1] = new RoadJunctionGap { From = merged[^1].From, To = MathF.Max(merged[^1].To, gap.To) };
				continue;
			}

			merged.Add(gap);
		}

		return merged;
	}



	private void BuildJunctionObjects(Dictionary<RoadJunction, RoadJunctionComponent> _Objects)
	{
		foreach (var junction in m_Junctions)
		{
			var component = _Objects.TryGetValue(junction, out var existing) ? existing : CreateJunctionObject();

			var signature = BuildSignature(junction);
			var lineDefinitions = BuildLineDefinitions(junction);

			if (!component.NeedsRebuild(signature, lineDefinitions))
				continue;

			component.JunctionKey = junction.Key;
			component.ArmCount = junction.Arms.Count;
			component.GameObject.Name = $"Junction ({junction.Arms.Count} arms)";
			component.GameObject.WorldPosition = junction.Center;
			component.GameObject.WorldRotation = Rotation.Identity;

			BuildJunctionMeshes(junction, component.GameObject);

			component.MarkBuilt(signature, lineDefinitions);
		}
	}



	/// <summary>Everything the junction's surfaces are built from, so an unchanged junction can be left alone.</summary>
	private static float[] BuildSignature(RoadJunction _Junction)
	{
		var signature = new float[1 + _Junction.Arms.Count * 14];
		var index = 0;

		signature[index++] = _Junction.CornerSetback;

		foreach (var arm in _Junction.Arms)
		{
			var stopLineFrom = 0.0f;
			var stopLineTo = 0.0f;

			if (arm.Road.IsValid())
				arm.Road.TryGetIncomingLaneSpan(arm.Forward, out stopLineFrom, out stopLineTo);

			// The stop line's own measurements, plus the span it is drawn across — the lane layout enters the signature
			// through that span, so re-pointing a lane the other way moves the marking with it.
			signature[index++] = arm.Road.IsValid() ? arm.Road.StopLineWidth : 0.0f;
			signature[index++] = arm.Road.IsValid() ? arm.Road.StopLineSetback : 0.0f;
			signature[index++] = stopLineFrom;
			signature[index++] = stopLineTo;

			signature[index++] = arm.CutFrame.Position.x;
			signature[index++] = arm.CutFrame.Position.y;
			signature[index++] = arm.CutFrame.Position.z;
			signature[index++] = arm.Right.x;
			signature[index++] = arm.Right.y;

			// The surface height is blended from the arms' planes, so their tilt is part of what the mesh is built from.
			signature[index++] = arm.CutFrame.Rotation.Up.x;
			signature[index++] = arm.CutFrame.Rotation.Up.y;
			signature[index++] = arm.HalfRoadWidth;
			signature[index++] = arm.SidewalkWidth;
			signature[index++] = arm.SidewalkHeight;
		}

		return signature;
	}



	/// <summary>The marking asset each arm draws with, in arm order — the part of the junction no number describes.</summary>
	private static RoadLineDefinition[] BuildLineDefinitions(RoadJunction _Junction)
	{
		var definitions = new RoadLineDefinition[_Junction.Arms.Count];

		for (var i = 0; i < _Junction.Arms.Count; i++)
		{
			var road = _Junction.Arms[i].Road;

			definitions[i] = road.IsValid() ? road.StopLineDefinition : null;
		}

		return definitions;
	}



	private RoadJunctionComponent CreateJunctionObject()
	{
		var go = new GameObject(GameObject, true, "Junction");
		go.Tags.Add(JunctionTag);

		return go.AddComponent<RoadJunctionComponent>();
	}



	private void BuildJunctionMeshes(RoadJunction _Junction, GameObject _Object)
	{
		foreach (var child in _Object.Children.ToList())
			child.Destroy();

		var rim = RoadJunctionMesh.BuildRim(_Junction);

		if (rim.Count < 3)
			return;

		var origin = _Object.WorldTransform;
		var reference = _Junction.Arms[0].Road;

		var roadMaterial = RoadMaterial ?? reference.RoadSurfaceMaterial ?? Material.Load("materials/dev/reflectivity_30.vmat");
		var sidewalkMaterial = SidewalkMaterial ?? reference.SidewalkSurfaceMaterial ?? Material.Load("materials/dev/reflectivity_70.vmat");

		var roadRepeat = RoadTextureRepeat > 0.0f ? RoadTextureRepeat : reference.RoadSurfaceTextureRepeat;
		var sidewalkRepeat = SidewalkTextureRepeat > 0.0f ? SidewalkTextureRepeat : reference.SidewalkSurfaceTextureRepeat;

		CreateMeshChild(_Object, "Road", RoadJunctionMesh.BuildRoad(_Junction, rim, origin, roadMaterial, roadRepeat));

		if (rim.Any(sample => sample.SidewalkToNext && sample.SidewalkHeight > 0.0f))
			CreateMeshChild(_Object, "Sidewalk", RoadJunctionMesh.BuildSidewalk(rim, origin, sidewalkMaterial, sidewalkRepeat));

		if (_Junction.Arms.Any(RoadJunctionMesh.HasStopLine))
			CreateLineMeshChild(_Object, "Lines", RoadJunctionMesh.BuildStopLines(_Junction, origin));
	}



	private static void CreateMeshChild(GameObject _Parent, string _Name, PolygonMesh _Mesh)
	{
		var child = new GameObject(_Parent, true, _Name);

		var meshComponent = child.AddComponent<MeshComponent>();
		meshComponent.Mesh = _Mesh;
		meshComponent.SmoothingAngle = 40.0f;
	}



	/// <summary>Markings lie on top of a surface that already has collision and casts the shadows, so they carry neither.</summary>
	private static void CreateLineMeshChild(GameObject _Parent, string _Name, PolygonMesh _Mesh)
	{
		var child = new GameObject(_Parent, true, _Name);

		var meshComponent = child.AddComponent<MeshComponent>();
		meshComponent.Mesh = _Mesh;
		meshComponent.Collision = MeshComponent.CollisionType.None;
		meshComponent.RenderType = ModelRenderer.ShadowRenderType.Off;
		meshComponent.SmoothingAngle = 40.0f;
		meshComponent.Static = true;
	}



	private void ClearJunctions()
	{
		m_Junctions.Clear();
		m_RoadStates.Clear();

		foreach (var child in GameObject.Children.Where(child => child.Tags.Has(JunctionTag)).ToList())
			child.Destroy();
	}



	private void ClearRoadGaps()
	{
		if (!Scene.IsValid())
			return;

		foreach (var road in Scene.GetAll<RoadComponent>())
		{
			if (road.IsValid())
				road.SetJunctionGaps([]);
		}
	}
}
