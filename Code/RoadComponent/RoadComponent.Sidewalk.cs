using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// One side of a road's paved cross-section at a single frame. <see cref="Inner"/> is the road edge and
/// <see cref="Outer"/> the outer edge of the sidewalk, both at road level; the two <c>Top</c> points are the same edges
/// lifted to the top of the kerb. Deliberately the same four points <see cref="RoadJunctionRimSample"/> carries, so a
/// road's cross-section and the junction it runs into describe the same shape.
/// </summary>
public readonly struct RoadCrossSection
{
	public Vector3 Inner { get; init; }
	public Vector3 Outer { get; init; }
	public Vector3 InnerTop { get; init; }
	public Vector3 OuterTop { get; init; }
}

/// <summary>The outer edge of one side of a road over one uninterrupted run, in world space and at the top of the kerb.</summary>
public readonly struct RoadEdgeRun
{
	public Vector3[] Points { get; init; }
	public float From { get; init; }
	public float To { get; init; }
}

public partial class RoadComponent
{
	/// <summary>
	/// This will prevent the sidewalk from being rebuilt if any property is edited or if the road component get disable and re-enabled.
	/// Really useful if you plan to edit the mesh with the mapping tool so you don't accidently erase/rebuild the sidewalk.
	/// </summary>
	[Property(Title = "🔒 Locked"), Feature("Sidewalk")] private bool IsSidewalkLocked { get; set; } = false;
	[Property, FeatureEnabled("Sidewalk", Icon = "directions_walk", Tint = EditorTint.Blue)] private bool HasSidewalk { get; set { field = value; IsDirty = true; } } = true;
	[Property(Title = "Material"), Feature("Sidewalk")] private Material SidewalkMaterial { get; set { field = value; IsDirty = true; } }
	[Property(Title = "Width"), Feature("Sidewalk"), Range(10.0f, 500.0f)] public float SidewalkWidth { get; set { field = value; IsDirty = true; } } = 150.0f;
	[Property(Title = "Height"), Feature("Sidewalk"), Range(0.1f, 100.0f)] public float SidewalkHeight { get; set { field = value; IsDirty = true; } } = 5.0f;
	[Property(Title = "Inner Bevel"), Feature("Sidewalk"), Range(0.0f, 100.0f)] private float SidewalkBevel { get; set { field = value; IsDirty = true; } } = 0.0f;
	[Property(Title = "Texture Repeat"), Feature("Sidewalk")] private float SidewalkTextureRepeat { get; set { field = value.Clamp(1.0f, 100000.0f); IsDirty = true; } } = 200.0f;



	/// <summary>
	/// The four points one side of the road's paved surface has at <paramref name="_Frame"/>, in the frame's own space.
	/// Every consumer of the road's silhouette goes through here — the sidewalk mesh and the block boundary both — because
	/// the block has to start on exactly the line the kerb ends on or there is a sliver of void between the two.
	/// A road without a sidewalk collapses this to the road edge, which is then what the block butts up against.
	/// </summary>
	private RoadCrossSection GetSidewalkCrossSection(Transform _Frame, bool _IsLeftSide)
	{
		var sign = _IsLeftSide ? -1.0f : 1.0f;

		var position = _Frame.Position;
		var right = _Frame.Rotation.Right;
		var up = _Frame.Rotation.Up;

		var width = HasSidewalk ? SidewalkWidth : 0.0f;
		var height = HasSidewalk ? SidewalkHeight : 0.0f;
		var bevel = HasSidewalk ? SidewalkBevel.Clamp(0.0f, SidewalkWidth) : 0.0f;

		var innerEdge = RoadWidth * 0.5f;
		var outer = position + right * (sign * (innerEdge + width));

		return new RoadCrossSection
		{
			Inner = position + right * (sign * innerEdge),
			Outer = outer,

			// The inner-top point is pushed outward by the bevel, which is what turns the vertical kerb face into a slope.
			InnerTop = position + right * (sign * (innerEdge + bevel)) + up * height,
			OuterTop = outer + up * height
		};
	}



	private readonly List<RoadEdgeRun>[] m_OuterEdgeRuns = new List<RoadEdgeRun>[2];
	private RoadJunctionState m_OuterEdgeState;



	/// <summary>
	/// The outer edge of one side of this road, in world space, split into the same runs the surfaces are built from.
	/// This is the road's contribution to the outline of the blocks either side of it — see <see cref="RoadBlockSolver"/>.
	/// Cached until the road changes, for the same reason <see cref="GetWorldFrames"/> is: the block solver asks every
	/// road for both its sides on every frame of a drag, and resampling the spline that often is what makes a big city
	/// crawl. Treat the result as read-only; it is the live cache, not a copy.
	/// </summary>
	public List<RoadEdgeRun> GetOuterEdgeRuns(bool _IsLeftSide)
	{
		var state = JunctionState;
		var side = _IsLeftSide ? 0 : 1;

		if (!m_OuterEdgeState.Equals(state))
		{
			m_OuterEdgeRuns[0] = null;
			m_OuterEdgeRuns[1] = null;
			m_OuterEdgeState = state;
		}

		if (m_OuterEdgeRuns[side] is not null)
			return m_OuterEdgeRuns[side];

		var transform = WorldTransform;
		var runs = GetSplineFrameRunsWithRange();
		var edges = new List<RoadEdgeRun>(runs.Count);

		foreach (var run in runs)
		{
			var points = new Vector3[run.Frames.Length];

			for (var i = 0; i < run.Frames.Length; i++)
				points[i] = transform.PointToWorld(GetSidewalkCrossSection(run.Frames[i], _IsLeftSide).OuterTop);

			edges.Add(new RoadEdgeRun { Points = points, From = run.From, To = run.To });
		}

		m_OuterEdgeRuns[side] = edges;

		return edges;
	}



	private void BuildSidewalkMesh()
	{
		if (!HasSidewalk)
			return;

		var runs = GetSplineFrameRuns();

		if (runs.Count == 0)
			return;

		var polygonMesh = new PolygonMesh();
		var material = SidewalkMaterial ?? Material.Load("materials/dev/reflectivity_70.vmat");

		foreach (var frames in runs)
			AddSidewalkRun(polygonMesh, material, frames);

		CreateSidewalkMeshComponent(polygonMesh);
	}



	private void AddSidewalkRun(PolygonMesh _PolygonMesh, Material _Material, Transform[] _Frames)
	{
		var frameVertices = new HalfEdgeMesh.VertexHandle[_Frames.Length][];

		var roadEdgeOffset = RoadWidth * 0.5f;

		var leftInnerEdge = -roadEdgeOffset;
		var leftOuterEdge = -(roadEdgeOffset + SidewalkWidth);

		var rightInnerEdge = roadEdgeOffset;
		var rightOuterEdge = roadEdgeOffset + SidewalkWidth;

		// bevelV is the sloped kerb face's length in UV space, so its texture follows the slope instead of stretching.
		var bevel = SidewalkBevel.Clamp(0.0f, SidewalkWidth);
		var bevelV = new Vector2(bevel, SidewalkHeight).Length / SidewalkTextureRepeat;

		var leftAvgUVDist = 0f;
		var rightAvgUVDist = 0f;

		for (var i = 0; i < _Frames.Length; i++)
		{
			var left = GetSidewalkCrossSection(_Frames[i], true);
			var right = GetSidewalkCrossSection(_Frames[i], false);

			frameVertices[i] = _PolygonMesh.AddVertices(
				left.Inner, left.Outer, left.InnerTop, left.OuterTop,
				right.Inner, right.Outer, right.InnerTop, right.OuterTop);
		}

		for (var i = 0; i < _Frames.Length - 1; i++)
		{
			var v2 = SidewalkHeight / SidewalkTextureRepeat;

			var f0 = _Frames[i];
			var f1 = _Frames[i + 1];

			var r0 = f0.Rotation.Right;
			var r1 = f1.Rotation.Right;

			var p0 = f0.Position;
			var p1 = f1.Position;

			// Left sidewalk positions
			var lb0 = p0 + r0 * leftInnerEdge;
			var lb1 = p1 + r1 * leftInnerEdge;

			var lo0 = p0 + r0 * leftOuterEdge;
			var lo1 = p1 + r1 * leftOuterEdge;

			// Right sidewalk positions
			var rb0 = p0 + r0 * rightInnerEdge;
			var rb1 = p1 + r1 * rightInnerEdge;

			var ro0 = p0 + r0 * rightOuterEdge;
			var ro1 = p1 + r1 * rightOuterEdge;

			var leftInnerLen3D = Vector3.DistanceBetween(lb0, lb1);
			var leftOuterLen3D = Vector3.DistanceBetween(lo0, lo1);
			var rightInnerLen3D = Vector3.DistanceBetween(rb0, rb1);
			var rightOuterLen3D = Vector3.DistanceBetween(ro0, ro1);

			var leftAvgV0 = leftAvgUVDist;
			var rightAvgV0 = rightAvgUVDist;

			leftAvgUVDist += ((leftInnerLen3D + leftOuterLen3D) * 0.5f) / SidewalkTextureRepeat;
			rightAvgUVDist += ((rightInnerLen3D + rightOuterLen3D) * 0.5f) / SidewalkTextureRepeat;

			var leftAvgV1 = leftAvgUVDist;
			var rightAvgV1 = rightAvgUVDist;

			MeshUtility.AddTexturedQuad(
				_PolygonMesh,
				_Material,
				frameVertices[i][2], frameVertices[i + 1][2], frameVertices[i + 1][3], frameVertices[i][3],
				new Vector2(0, leftAvgV0), new Vector2(0, leftAvgV1), new Vector2(1, leftAvgV1), new Vector2(1, leftAvgV0));

			MeshUtility.AddTexturedQuad(
				_PolygonMesh,
				_Material,
				frameVertices[i][0], frameVertices[i + 1][0], frameVertices[i + 1][2], frameVertices[i][2],
				new Vector2(bevelV, leftAvgV0), new Vector2(bevelV, leftAvgV1), new Vector2(0, leftAvgV1), new Vector2(0, leftAvgV0));

			MeshUtility.AddTexturedQuad(
				_PolygonMesh,
				_Material,
				frameVertices[i][1], frameVertices[i][3], frameVertices[i + 1][3], frameVertices[i + 1][1],
				new Vector2(1 - v2, 1 - leftAvgV0), new Vector2(1, 1 - leftAvgV0), new Vector2(1, 1 - leftAvgV1), new Vector2(1 - v2, 1 - leftAvgV1));

			MeshUtility.AddTexturedQuad(
				_PolygonMesh,
				_Material,
				frameVertices[i][6], frameVertices[i][7], frameVertices[i + 1][7], frameVertices[i + 1][6],
				new Vector2(0, rightAvgV0), new Vector2(1, rightAvgV0), new Vector2(1, rightAvgV1), new Vector2(0, rightAvgV1));

			MeshUtility.AddTexturedQuad(
				_PolygonMesh,
				_Material,
				frameVertices[i][4], frameVertices[i][6], frameVertices[i + 1][6], frameVertices[i + 1][4],
				new Vector2(bevelV, rightAvgV0), new Vector2(0, rightAvgV0), new Vector2(0, rightAvgV1), new Vector2(bevelV, rightAvgV1));

			MeshUtility.AddTexturedQuad(
				_PolygonMesh,
				_Material,
				frameVertices[i][5], frameVertices[i + 1][5], frameVertices[i + 1][7], frameVertices[i][7],
				new Vector2(1 - v2, 1 - rightAvgV0), new Vector2(1 - v2, 1 - rightAvgV1), new Vector2(1, 1 - rightAvgV1), new Vector2(1, 1 - rightAvgV0));
		}
	}



	private void CreateSidewalkMeshComponent(PolygonMesh _PolygonMesh)
	{
		var child = new GameObject(GameObject, true, "Sidewalk");
		child.Tags.Add(RoadMeshTag);
		child.Tags.Add(SidewalkSurfaceTag);

		var meshComponent = child.AddComponent<MeshComponent>();
		meshComponent.Mesh = _PolygonMesh;
		meshComponent.SmoothingAngle = 40.0f;
	}



	private void EnsureSidewalkMeshExist()
	{
		if (SandboxUtility.IsInPlayMode)
			return;

		if (IsSidewalkLocked)
			return;

		if (HasGeneratedMeshChildren(SidewalkSurfaceTag))
			return;

		BuildSidewalkMesh();
	}
}
