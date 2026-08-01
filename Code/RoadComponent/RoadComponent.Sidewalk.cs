using Sandbox;

namespace RedSnail.RoadTool;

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

		// Inner-edge bevel: push the inner-top vertices OUTWARD so the vertical curb face becomes a slope. Only the inner
		// edge moves — the top and outer faces (and their UVs) are untouched. bevelV is the slope's length in UV space,
		// so the curb-face texture follows the slope instead of stretching. bevel = 0 reproduces the old vertical curb.
		var bevel = SidewalkBevel.Clamp(0.0f, SidewalkWidth);
		var bevelV = new Vector2(bevel, SidewalkHeight).Length / SidewalkTextureRepeat;

		var leftAvgUVDist = 0f;
		var rightAvgUVDist = 0f;

		for (var i = 0; i < _Frames.Length; i++)
		{
			var frame = _Frames[i];
			var u = frame.Rotation.Up;
			var r = frame.Rotation.Right;
			var p = frame.Position;

			var lb = p + r * leftInnerEdge;
			var lo = p + r * leftOuterEdge;
			var lt = p + r * (leftInnerEdge - bevel) + u * SidewalkHeight;  // inner-top pushed outward → sloped curb face
			var lto = lo + u * SidewalkHeight;

			var rb = p + r * rightInnerEdge;
			var ro = p + r * rightOuterEdge;
			var rt = p + r * (rightInnerEdge + bevel) + u * SidewalkHeight;
			var rto = ro + u * SidewalkHeight;

			frameVertices[i] = _PolygonMesh.AddVertices(lb, lo, lt, lto, rb, ro, rt, rto);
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
