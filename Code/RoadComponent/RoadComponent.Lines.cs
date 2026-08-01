using System;
using Sandbox;

namespace RedSnail.RoadTool;

public partial class RoadComponent
{
	[Property, FeatureEnabled("Lines", Icon = "show_chart", Tint = EditorTint.Yellow), Change] private bool HasLines { get; set; } = false;
	[Property(Title = "Lines"), Feature("Lines")] public RoadLineDefinition[] LineDefinitions { get; set { field = value; IsDirty = true; } }
	[Property(Title = "Offset"), Feature("Lines"), Range(0.01f, 1.0f)] private float LinesOffset { get; set { field = value; IsDirty = true; } } = 0.1f;
	[Property(Title = "Width"), Feature("Lines"), Range(1.0f, 50.0f)] private float LinesWidth { get; set { field = value; IsDirty = true; } } = 5.0f;
	[Property(Title = "Extra Spacing"), Feature("Lines"), Range(0.0f, 1000.0f)] private float LinesExtraSpacing { get; set { field = value; IsDirty = true; } } = 0.0f;
	[Property(Title = "Texture Repeat"), Feature("Lines")] private float LinesTextureRepeat { get; set { field = value.Clamp(1.0f, 100000.0f); IsDirty = true; } } = 10.0f;



	private void OnHasLinesChanged(bool _OldValue, bool _NewValue)
	{
		IsDirty = true;
	}



	private void CreateLines()
	{
		EnsureLinesMeshExist();
	}



	private void UpdateLines()
	{
	}



	private void RemoveLines()
	{
		RemoveGeneratedMeshChildren(LineSurfaceTag);
	}



	private void EnsureLinesMeshExist()
	{
		if (SandboxUtility.IsInPlayMode)
			return;

		if (HasGeneratedMeshChildren(LineSurfaceTag))
			return;

		BuildLinesMesh();
	}



	private void RebuildLinesMesh()
	{
		if (SandboxUtility.IsInPlayMode)
			return;

		RemoveGeneratedMeshChildren(LineSurfaceTag);
		BuildLinesMesh();
	}



	private void BuildLinesMesh()
	{
		if (!HasLines || LineDefinitions == null || LineDefinitions.Length == 0)
			return;

		var runs = GetSplineFrameRuns();

		if (runs.Count == 0)
			return;

		var roadWidth = RoadWidth + LinesExtraSpacing;
		var lineSpacing = roadWidth / (LineDefinitions.Length + 1);

		var polygonMeshes = new PolygonMesh[LineDefinitions.Length];
		for (var i = 0; i < LineDefinitions.Length; i++)
			polygonMeshes[i] = new PolygonMesh();

		// Kept across runs so a dashed line picks its pattern back up on the far side of a junction instead of restarting.
		var lineDistances = new float[LineDefinitions.Length];

		foreach (var frames in runs)
		{
			for (var i = 0; i < frames.Length - 1; i++)
			{
				var f0 = frames[i];
				var f1 = frames[i + 1];

				var p0 = f0.Position;
				var p1 = f1.Position;

				var right0 = f0.Rotation.Right;

				for (var line = 0; line < LineDefinitions.Length; line++)
				{
					var offsetFromCenter = ((line + 1) * lineSpacing) - (roadWidth * 0.5f);

					var center0 =
						p0 +
						f0.Rotation.Right * offsetFromCenter +
						f0.Rotation.Up * LinesOffset;

					var center1 =
						p1 +
						f1.Rotation.Right * offsetFromCenter +
						f1.Rotation.Up * LinesOffset;

					var segmentLength = Vector3.DistanceBetween(center0, center1);
					var dir = (center1 - center0).Normal;

					var remaining = segmentLength;
					var curCenter = center0;

					var dashSpacing = LineDefinitions[line]?.DashSpacing ?? 0.0f;
					var dashFillRatio = LineDefinitions[line]?.DashFillRatio ?? 1.0f;
					var dashLength = dashSpacing * dashFillRatio;
					var halfWidth = LinesWidth * 0.5f;

					var polygonMesh = polygonMeshes[line];
					var material = LineDefinitions[line]?.Material ?? Material.Load("materials/default.vmat");

					while (remaining > 0.001f)
					{
						var linePos = lineDistances[line];
						var cyclePos = dashSpacing > 0 ? linePos % dashSpacing : 0;

						if (cyclePos < 0.0001f)
							cyclePos = 0.0f;

						if (dashSpacing > 0 && dashSpacing - cyclePos < 0.0001f)
							cyclePos = dashSpacing;

						var inDash = dashSpacing <= 0 || cyclePos <= dashLength - 0.0001f;

						float step;

						if (dashSpacing <= 0)
							step = remaining;
						else if (inDash)
							step = dashLength - cyclePos;
						else
							step = dashSpacing - cyclePos;

						step = Math.Max(step, 0.01f);
						step = Math.Min(step, remaining);

						var nextCenter = curCenter + dir * step;

						if (inDash)
						{
							var l0 = curCenter - right0 * halfWidth;
							var r0 = curCenter + right0 * halfWidth;
							var l1 = nextCenter - right0 * halfWidth;
							var r1 = nextCenter + right0 * halfWidth;

							var v0 = linePos / LinesTextureRepeat;
							var v1 = (linePos + step) / LinesTextureRepeat;

							var verts = polygonMesh.AddVertices(l0, r0, r1, l1);
							MeshUtility.AddTexturedQuad(polygonMesh, material, verts[0], verts[1], verts[2], verts[3],
								new Vector2(0, v0), new Vector2(1, v0),
								new Vector2(1, v1), new Vector2(0, v1));
						}

						lineDistances[line] += step;
						curCenter = nextCenter;
						remaining -= step;
					}
				}
			}
		}

		for (var line = 0; line < LineDefinitions.Length; line++)
		{
			var child = new GameObject(GameObject, true, $"Line_{line}");
			child.Tags.Add(LineSurfaceTag);

			var meshComponent = child.AddComponent<MeshComponent>();
			meshComponent.Mesh = polygonMeshes[line];
			meshComponent.Collision = MeshComponent.CollisionType.None;
			meshComponent.RenderType = ModelRenderer.ShadowRenderType.Off;
			meshComponent.SmoothingAngle = 40.0f;
			meshComponent.Static = true;
		}
	}
}
