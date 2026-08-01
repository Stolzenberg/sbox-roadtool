using Sandbox;

namespace RedSnail.RoadTool;

public partial class RoadComponent
{
	/// <summary>
	/// This will prevent the road from being rebuilt if any property is edited or if the road component get disable and re-enabled.
	/// Really useful if you plan to edit the mesh with the mapping tool so you don't accidently erase/rebuild the road.
	/// </summary>
	[Property(Title = "🔒 Locked"), Feature("Road")] private bool IsRoadLocked { get; set; } = false;
	[Property(Title = "Material"), Feature("Road", Icon = "fork_left", Tint = EditorTint.Green)] private Material RoadMaterial { get; set { field = value; IsDirty = true; } }
	[Property(Title = "Width"), Feature("Road"), Range(10.0f, 1000.0f)] public float RoadWidth { get; set { field = value; IsDirty = true; } } = 500.0f;
	[Property(Title = "Precision"), Feature("Road"), Range(10.0f, 100.0f)] private float RoadPrecision { get; set { field = value.Clamp(1.0f, 10000.0f); IsDirty = true; } } = 40.0f;
	[Property(Title = "Texture Repeat"), Feature("Road")] private float RoadTextureInchesPerRepeat { get; set { field = value.Clamp(1.0f, 100000.0f); IsDirty = true; } } = 500.0f;



	private void BuildRoadMesh()
	{
		var runs = GetSplineFrameRuns();

		if (runs.Count == 0)
			return;

		var polygonMesh = new PolygonMesh();
		var material = RoadMaterial ?? Material.Load("materials/dev/reflectivity_30.vmat");
		var halfWidth = RoadWidth * 0.5f;

		foreach (var frames in runs)
			AddRoadRun(polygonMesh, material, frames, halfWidth, RoadTextureInchesPerRepeat);

		CreateRoadMeshComponent(polygonMesh);
	}



	private static void AddRoadRun(PolygonMesh _PolygonMesh, Material _Material, Transform[] _Frames, float _HalfWidth, float _TextureRepeat)
	{
		var frameVertices = new HalfEdgeMesh.VertexHandle[_Frames.Length][];

		for (var i = 0; i < _Frames.Length; i++)
		{
			var frame = _Frames[i];
			var p = frame.Position;
			var right = frame.Rotation.Right;
			var l = p - right * _HalfWidth;
			var r = p + right * _HalfWidth;

			frameVertices[i] = _PolygonMesh.AddVertices(l, r);
		}

		for (var i = 0; i < _Frames.Length - 1; i++)
		{
			var f0 = _Frames[i];
			var f1 = _Frames[i + 1];

			var p0 = f0.Position;
			var p1 = f1.Position;

			var right0 = f0.Rotation.Right;
			var right1 = f1.Rotation.Right;

			var l0 = p0 - right0 * _HalfWidth;
			var r0 = p0 + right0 * _HalfWidth;
			var l1 = p1 - right1 * _HalfWidth;
			var r1 = p1 + right1 * _HalfWidth;

			var uv00 = new Vector2(l0.x, l0.y) / _TextureRepeat;
			var uv10 = new Vector2(r0.x, r0.y) / _TextureRepeat;
			var uv11 = new Vector2(r1.x, r1.y) / _TextureRepeat;
			var uv01 = new Vector2(l1.x, l1.y) / _TextureRepeat;

			MeshUtility.AddTexturedQuad(_PolygonMesh, _Material, frameVertices[i][0], frameVertices[i][1], frameVertices[i + 1][1], frameVertices[i + 1][0], uv00, uv10, uv11, uv01);
		}
	}



	private void CreateRoadMeshComponent(PolygonMesh _PolygonMesh)
	{
		var child = new GameObject(GameObject, true, "Road");
		child.Tags.Add(RoadMeshTag);
		child.Tags.Add(RoadSurfaceTag);

		var meshComponent = child.AddComponent<MeshComponent>();
		meshComponent.Mesh = _PolygonMesh;
		meshComponent.SmoothingAngle = 40.0f;
	}



	private void EnsureRoadMeshExist()
	{
		if (SandboxUtility.IsInPlayMode)
			return;

		if (IsRoadLocked)
			return;

		if (HasGeneratedMeshChildren(RoadSurfaceTag))
			return;

		BuildRoadMesh();
	}
}
