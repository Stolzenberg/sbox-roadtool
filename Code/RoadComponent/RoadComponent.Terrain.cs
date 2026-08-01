using System;
using System.Linq;
using Sandbox;

namespace RedSnail.RoadTool;

public enum TerrainTextureLayer
{
	Base,
	Overlay
}

public partial class RoadComponent
{
	[Property, Feature("Terrain", Icon = "landscape", Tint = EditorTint.Green), Hide]
	private Terrain TerrainTarget { get; set; }

	[Property, Feature("Terrain"), Range(0f, 2000f)]
	public float TerrainFalloffRadius { get; set; } = 500f;

	[Property, Feature("Terrain"), Range(10f, 500f)]
	public float TerrainStepPrecision { get; set; } = 50f;

	[Property, Feature("Terrain"), Range(-10f, 10f)]
	public float TerrainHeightOffset { get; set; } = 0f;

	[Property, Feature("Terrain"), Range(0f, 100f)]
	public float TerrainRoadInset { get; set; } = 10f;

	[Property, Feature("Terrain"), Group("Texture"), Range(100f, 1000f)]
	public float TerrainEdgeRadius { get; set; } = 500f;

	[Property, Feature("Terrain"), Group("Texture")]
	public TerrainTextureLayer TerrainTargetLayer { get; set; } = TerrainTextureLayer.Overlay;

	[Property, Feature("Terrain"), Group("Texture"), Range(0f, 1f)]
	public float TerrainTextureNoise { get; set; } = 0.2f;

	[Property, Feature("Terrain"), Group("Texture")]
	public TerrainMaterial[] TerrainEdgeMaterials { get; set; } = Array.Empty<TerrainMaterial>();

	[Property, Feature("Terrain"), Group("Texture")]
	public Gradient TerrainEdgeBlendGradient = new Gradient(
		new Gradient.ColorFrame(0, Color.White),
		new Gradient.ColorFrame(1, Color.White.WithAlpha(0f))
	);



	[Button("Apply to the Ground"), Feature("Terrain")]
	private void ApplyTerrainToGround()
	{
		if (!Scene.IsEditor)
			return;

		AdaptTerrainToRoad();
	}



	/// <summary> 
	/// Adapts the terrain geometry to the spline shape.
	/// </summary>
	public void AdaptTerrainToRoad()
	{
		if (!TerrainTarget.IsValid())
		{
			// Always take the closest terrain
			TerrainTarget = Scene.GetAllComponents<Terrain>().OrderBy(x => x.WorldPosition.DistanceSquared(WorldPosition)).FirstOrDefault();
		}

		if (!TerrainTarget.IsValid())
		{
			Log.Warning("RoadTool: No valid TerrainTarget found in scene.");
			return;
		}

		if (Spline == null || Spline.PointCount < 2)
			return;

		var storage = TerrainTarget.Storage;
		if (storage == null || storage.HeightMap == null)
		{
			Log.Warning("RoadTool: Terrain Storage or HeightMap is missing.");
			return;
		}

		// Terrain and Road Parameters
		var resolution = storage.Resolution;
		var terrainSize = storage.TerrainSize;
		var terrainMaxHeight = storage.TerrainHeight;
		var halfSize = terrainSize * 0.5f;
		var roadWidthHalf = RoadWidth * 0.5f;
		var sidewalkWidth = HasSidewalk ? SidewalkWidth : 0f;
		var sidewalkTransitionRadius = roadWidthHalf + (sidewalkWidth * 0.5f);
		var sidewalkOuterRadius = roadWidthHalf + sidewalkWidth;
		var totalRadius = sidewalkOuterRadius + TerrainFalloffRadius;

		// Initialization of calculation buffers
		var heightMap = storage.HeightMap;
		var updatedHeights = new float[heightMap.Length];
		var bestDistance = new float[heightMap.Length];
		for (var i = 0; i < heightMap.Length; i++)
		{
			updatedHeights[i] = (heightMap[i] / (float)ushort.MaxValue) * terrainMaxHeight;
			bestDistance[i] = float.MaxValue;
		}

		// Spline Sampling — respect AutoSimplify to match the actual road geometry
		GetSplineFrameData(out var frames, out var usedIndices, Math.Max(5f, TerrainStepPrecision));

		var segCount = usedIndices.Count;
		var localPositions = new Vector3[segCount];
		var roadRightLocals = new Vector3[segCount];

		// Coordinate system detection (once, based on world position)
		var centerLocal = TerrainTarget.Transform.World.PointToLocal(WorldPosition);
		var localIsCentered = centerLocal.x < 0f || centerLocal.x > terrainSize || centerLocal.y < 0f || centerLocal.y > terrainSize;
		var coordOffset = localIsCentered ? halfSize : 0f;

		for (var i = 0; i < segCount; i++)
		{
			var frame = frames[usedIndices[i]];
			var worldPos = WorldTransform.PointToWorld(frame.Position);
			var worldRight = WorldRotation * frame.Rotation.Right;
			localPositions[i] = TerrainTarget.Transform.World.PointToLocal(worldPos);
			roadRightLocals[i] = TerrainTarget.Transform.World.Rotation.Inverse * worldRight;
		}

		// Working area bounding box (covers all segments + falloff)
		var flatPoints = localPositions.Select(p => p.WithZ(0)).ToArray();
		var localBounds = BBox.FromPoints(flatPoints);
		var ixMin = Math.Clamp((int)MathF.Floor((localBounds.Mins.x + coordOffset - totalRadius) / terrainSize * (resolution - 1)), 0, resolution - 1);
		var ixMax = Math.Clamp((int)MathF.Ceiling((localBounds.Maxs.x + coordOffset + totalRadius) / terrainSize * (resolution - 1)), 0, resolution - 1);
		var iyMin = Math.Clamp((int)MathF.Floor((localBounds.Mins.y + coordOffset - totalRadius) / terrainSize * (resolution - 1)), 0, resolution - 1);
		var iyMax = Math.Clamp((int)MathF.Ceiling((localBounds.Maxs.y + coordOffset + totalRadius) / terrainSize * (resolution - 1)), 0, resolution - 1);

		var hasModified = false;

		// Segment-query approach: for each pixel find the closest point on any road segment.
		// This correctly handles AutoSimplify where frames can be far apart.
		for (var ix = ixMin; ix <= ixMax; ix++)
		{
			for (var iy = iyMin; iy <= iyMax; iy++)
			{
				var nodeLocalX = (ix / (float)(resolution - 1)) * terrainSize - coordOffset;
				var nodeLocalY = (iy / (float)(resolution - 1)) * terrainSize - coordOffset;
				var pixelPos = new Vector3(nodeLocalX, nodeLocalY, 0);

				var minDist = float.MaxValue;
				var closestLocalPos = Vector3.Zero;
				var closestRoadRight = Vector3.Right;

				for (var s = 0; s < segCount - 1; s++)
				{
					var pA = localPositions[s].WithZ(0);
					var pB = localPositions[s + 1].WithZ(0);
					var ab = pB - pA;
					var abLenSq = ab.LengthSquared;
					var tSeg = abLenSq > 0.0001f ? Math.Clamp(Vector3.Dot(pixelPos - pA, ab) / abLenSq, 0f, 1f) : 0f;
					var d = Vector3.DistanceBetween(pixelPos, pA + tSeg * ab);

					if (d < minDist)
					{
						minDist = d;
						closestLocalPos = Vector3.Lerp(localPositions[s], localPositions[s + 1], tSeg);
						var rawRight = Vector3.Lerp(roadRightLocals[s], roadRightLocals[s + 1], tSeg);
						closestRoadRight = rawRight.LengthSquared > 0.0001f ? rawRight.Normal : Vector3.Right;
					}
				}

				if (minDist > totalRadius) continue;

				var index = iy * resolution + ix;

				// Height calculation with Roll and Offset
				var nodeLocal2D = new Vector2(nodeLocalX - closestLocalPos.x, nodeLocalY - closestLocalPos.y);
				var roadRight2D = new Vector2(closestRoadRight.x, closestRoadRight.y);
				if (roadRight2D.LengthSquared > 0.0001f) roadRight2D = roadRight2D.Normal;
				var lateral = Vector2.Dot(nodeLocal2D, roadRight2D);
				var rollHeightOffset = closestRoadRight.z * lateral;
				var roadCoreHeight = Math.Clamp(closestLocalPos.z + TerrainHeightOffset + rollHeightOffset, 0f, terrainMaxHeight);
				var roadUnderHeight = Math.Clamp(roadCoreHeight - TerrainRoadInset, 0f, terrainMaxHeight);
				var originalHeight = (heightMap[index] / (float)ushort.MaxValue) * terrainMaxHeight;

				float candidateHeight;
				if (minDist <= sidewalkTransitionRadius)
				{
					candidateHeight = roadUnderHeight;
				}
				else if (minDist <= sidewalkOuterRadius && sidewalkWidth > 0f)
				{
					candidateHeight = roadCoreHeight;
				}
				else
				{
					var transitionStart = sidewalkWidth > 0f ? sidewalkOuterRadius : roadWidthHalf;
					var transitionBaseHeight = sidewalkWidth > 0f ? roadCoreHeight : roadUnderHeight;
					var t = Math.Clamp((minDist - transitionStart) / TerrainFalloffRadius, 0f, 1f);
					var smoothT = t * t * (3f - 2f * t);
					candidateHeight = MathX.Lerp(transitionBaseHeight, originalHeight, smoothT);
				}

				if (minDist < bestDistance[index])
				{
					bestDistance[index] = minDist;
					updatedHeights[index] = candidateHeight;
					hasModified = true;
				}
			}
		}

		if (hasModified)
		{
			// Final encoding to ushort and GPU synchronization
			for (var i = 0; i < heightMap.Length; i++)
			{
				heightMap[i] = (ushort)MathF.Round(Math.Clamp(updatedHeights[i], 0f, terrainMaxHeight) / terrainMaxHeight * ushort.MaxValue);
			}

			storage.HeightMap = heightMap;
			storage.StateHasChanged();
			TerrainTarget.Create();

			Log.Info("RoadTool: Terrain terraformed successfully!");
		}
	}



	/// <summary>
	/// Applies the materials to the terrain based on the road shape and the blend gradient.
	/// </summary>
	public void PaintTerrainToRoad()
	{
		if (!TerrainTarget.IsValid() || TerrainEdgeMaterials == null || TerrainEdgeMaterials.Length == 0) return;

		var storage = TerrainTarget.Storage;
		if (storage == null || storage.ControlMap == null) return;

		// Setup Parameters
		var resolution = storage.Resolution;
		var terrainSize = storage.TerrainSize;
		var halfSize = terrainSize * 0.5f;
		var roadWidthHalf = RoadWidth * 0.5f;
		var totalRadius = roadWidthHalf + TerrainEdgeRadius;

		// Identify all material indices in the terrain storage 
		var materialsAdded = false;
		var materialIndices = new int[TerrainEdgeMaterials.Length];
		for (var m = 0; m < TerrainEdgeMaterials.Length; m++)
		{
			if (TerrainEdgeMaterials[m] == null) continue;

			var idx = storage.Materials.IndexOf(TerrainEdgeMaterials[m]);
			if (idx == -1)
			{
				storage.Materials.Add(TerrainEdgeMaterials[m]);
				idx = storage.Materials.Count - 1;
				materialsAdded = true;
			}

			// CompactTerrainMaterial only supports up to 32 materials (0-31)
			if (idx > 31)
			{
				Log.Error($"RoadTool: Terrain has too many materials ({idx}). Material '{TerrainEdgeMaterials[m].ResourceName}' cannot be painted.");
				idx = 0;
			}

			materialIndices[m] = idx;
		}

		if (materialsAdded)
		{
			storage.StateHasChanged();
			// We call Create to ensure the renderer knows about the new material resources
			TerrainTarget.Create();
		}

		GetSplineFrameData(out var frames, out var usedIndices, Math.Max(5f, TerrainStepPrecision));
		var usedFrames = usedIndices.Select(i => frames[i]);

		// Conversion of spline points to local terrain coordinates (Z=0)
		var localPoints = usedFrames.Select(f => TerrainTarget.Transform.World.PointToLocal(WorldTransform.PointToWorld(f.Position)).WithZ(0)).ToArray();

		// Coordinate system determination (Centered vs Corner) 
		var checkPos = TerrainTarget.Transform.World.PointToLocal(WorldPosition);
		var localIsCentered = checkPos.x < 0f || checkPos.x > terrainSize || checkPos.y < 0f || checkPos.y > terrainSize;
		var coordOffset = localIsCentered ? halfSize : 0f;

		// Definition of the working area (Road BBox + effect radius) 
		var localSplineBounds = BBox.FromPoints(localPoints);
		var ixMin = Math.Clamp((int)MathF.Floor((localSplineBounds.Mins.x + coordOffset - totalRadius) / terrainSize * (resolution - 1)), 0, resolution - 1);
		var ixMax = Math.Clamp((int)MathF.Ceiling((localSplineBounds.Maxs.x + coordOffset + totalRadius) / terrainSize * (resolution - 1)), 0, resolution - 1);
		var iyMin = Math.Clamp((int)MathF.Floor((localSplineBounds.Mins.y + coordOffset - totalRadius) / terrainSize * (resolution - 1)), 0, resolution - 1);
		var iyMax = Math.Clamp((int)MathF.Ceiling((localSplineBounds.Maxs.y + coordOffset + totalRadius) / terrainSize * (resolution - 1)), 0, resolution - 1);

		var hasModified = false;
		var controlMap = storage.ControlMap;

		// Iterate over the pixel grid in the road area
		for (var ix = ixMin; ix <= ixMax; ix++)
		{
			for (var iy = iyMin; iy <= iyMax; iy++)
			{
				var px = (ix / (float)(resolution - 1)) * terrainSize - coordOffset;
				var py = (iy / (float)(resolution - 1)) * terrainSize - coordOffset;
				var pixelPos = new Vector3(px, py, 0);

				// Find the shortest distance between this pixel and any spline segment
				var minDist = float.MaxValue;
				for (var s = 0; s < localPoints.Length - 1; s++)
				{
					var pA = localPoints[s];
					var pB = localPoints[s + 1];

					var ab = pB - pA;
					var ap = pixelPos - pA;
					var t_seg = Math.Clamp(Vector3.Dot(ap, ab) / ab.LengthSquared, 0f, 1f);
					var d = Vector3.DistanceBetween(pixelPos, pA + t_seg * ab);

					if (d < minDist) minDist = d;
				}

				if (minDist > totalRadius) continue;

				var index = iy * resolution + ix;
				var t = Math.Clamp((minDist - roadWidthHalf) / TerrainEdgeRadius, 0f, 1f);
				if (minDist <= roadWidthHalf) t = 0f;

				var blendStrength = TerrainEdgeBlendGradient.Evaluate(t).a;

				if (blendStrength > 0.01f)
				{
					var pixelNoise = ((float)((index * 1103515245 + 12345) & 0x7FFFFFFF) / 0x7FFFFFFF) * TerrainTextureNoise - (TerrainTextureNoise * 0.5f);
					var noisyT = Math.Clamp(t + pixelNoise, 0f, 1f);
					var noisyDistance = minDist + (pixelNoise * TerrainEdgeRadius);

					int materialIndex;
					if (noisyDistance <= roadWidthHalf)
					{
						materialIndex = materialIndices[0];
					}
					else
					{
						var edgeMatCount = materialIndices.Length - 1;
						var edgeIdx = edgeMatCount > 0 ? Math.Clamp((int)(noisyT * edgeMatCount), 0, edgeMatCount - 1) + 1 : 0;
						materialIndex = materialIndices[edgeIdx];
					}

					var packed = controlMap[index];
					var mat = new CompactTerrainMaterial(packed);

					if (TerrainTargetLayer == TerrainTextureLayer.Base)
					{
						mat.BaseTextureId = (byte)materialIndex;
						mat.BlendFactor = (byte)MathX.Lerp(mat.BlendFactor, 0, blendStrength);
					}
					else
					{
						mat.OverlayTextureId = (byte)materialIndex;
						mat.BlendFactor = (byte)MathX.Lerp(mat.BlendFactor, 255, blendStrength);
					}

					controlMap[index] = mat.Packed;
					hasModified = true;
				}
			}
		}

		if (hasModified)
		{
			storage.ControlMap = controlMap;
			storage.StateHasChanged();
			TerrainTarget.SyncGPUTexture();
		}
	}
}
