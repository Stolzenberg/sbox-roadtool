using System;
using System.Collections.Generic;
using System.Linq;
using HalfEdgeMesh;
using Sandbox;

namespace RedSnail.RoadTool;

public enum BridgePillarShape
{
	Square,
	Cylinder
}

public enum BridgeSide
{
	Left,
	Right,
	Both
}

public partial class RoadComponent
{
	private bool m_DoesBridgeNeedRebuild = false;
	private int m_BuiltBridgeSignature;

	private const string BridgeTag = "road_bridge";

	private const float BridgeMinimumLength = 32.0f;
	private const float BridgeTrimEpsilon = 1.0f;



	/// <summary>
	/// The deck's cross section, walked from the left road edge around the underside to the right road edge. Every
	/// point is an offset from the centerline, x along the frame's right vector and y along its up vector. A side the
	/// shape does not cover contributes no border and drops straight from the road edge to the underside, which leaves
	/// the road surface open towards whatever the deck runs alongside.
	/// </summary>
	private Vector2[] BuildBridgeProfile(float _InnerOffset, float _HeightOffset)
	{
		var outerOffset = _InnerOffset + BridgeBorderWidth;
		var topHeight = _HeightOffset + BridgeBorderHeight;
		var bottomHeight = _HeightOffset - BridgeBottomDepth;

		var profile = new List<Vector2> { new(-_InnerOffset, 0.0f) };

		if (CoversBridgeSide(BridgeSide.Left))
		{
			profile.Add(new Vector2(-_InnerOffset, topHeight));
			profile.Add(new Vector2(-outerOffset, topHeight));
			profile.Add(new Vector2(-outerOffset, bottomHeight));
		}

		profile.Add(new Vector2(-_InnerOffset, bottomHeight));
		profile.Add(new Vector2(_InnerOffset, bottomHeight));

		if (CoversBridgeSide(BridgeSide.Right))
		{
			profile.Add(new Vector2(outerOffset, bottomHeight));
			profile.Add(new Vector2(outerOffset, topHeight));
			profile.Add(new Vector2(_InnerOffset, topHeight));
		}

		profile.Add(new Vector2(_InnerOffset, 0.0f));

		return profile.ToArray();
	}



	private bool CoversBridgeSide(BridgeSide _Side) => BridgeShapeSides == _Side || BridgeShapeSides == BridgeSide.Both;



	private void CreateBridgeMesh(string _Name, Material _Material, Transform[] _Frames, int _SegmentCount, float _InnerOffset, float _HeightOffset, float _TextureRepeat)
	{
		var polygonMesh = new PolygonMesh();
		var frameCount = _SegmentCount + 1;
		var profile = BuildBridgeProfile(_InnerOffset, _HeightOffset);
		var verticesPerFrame = profile.Length;
		var positions = new Vector3[frameCount * verticesPerFrame];

		var bottomHeight = _HeightOffset - BridgeBottomDepth;

		for (var i = 0; i < frameCount; i++)
		{
			var frame = _Frames[i];
			var position = frame.Position;
			var right = frame.Rotation.Right;
			var up = frame.Rotation.Up;

			for (var pointIndex = 0; pointIndex < verticesPerFrame; pointIndex++)
			{
				var point = profile[pointIndex];

				positions[i * verticesPerFrame + pointIndex] = position + right * point.x + up * point.y;
			}
		}

		var vertices = polygonMesh.AddVertices(positions);

		var profileEdgeCount = verticesPerFrame - 1;
		var profileDistances = new float[verticesPerFrame];
		for (var i = 0; i < profileEdgeCount; i++)
		{
			var current = positions[i];
			var next = positions[i + 1];
			profileDistances[i + 1] = profileDistances[i] + Vector3.DistanceBetween(current, next) / _TextureRepeat;
		}

		var splineDistance = 0f;

		for (var segmentIndex = 0; segmentIndex < _SegmentCount; segmentIndex++)
		{
			var segmentTravel = Vector3.DistanceBetween(_Frames[segmentIndex].Position, _Frames[segmentIndex + 1].Position);
			var v0 = splineDistance / _TextureRepeat;
			var v1 = (splineDistance + segmentTravel) / _TextureRepeat;

			for (var edgeIndex = 0; edgeIndex < profileEdgeCount; edgeIndex++)
			{
				var currentIndex0 = segmentIndex * verticesPerFrame + edgeIndex;
				var nextIndex0 = currentIndex0 + 1;
				var currentIndex1 = (segmentIndex + 1) * verticesPerFrame + edgeIndex;
				var nextIndex1 = currentIndex1 + 1;
				var u0 = profileDistances[edgeIndex];
				var u1 = profileDistances[edgeIndex + 1];

				MeshUtility.AddTexturedQuad(
					polygonMesh,
					_Material,
					vertices[currentIndex0],
					vertices[currentIndex1],
					vertices[nextIndex1],
					vertices[nextIndex0],
					new Vector2(u0, v0),
					new Vector2(u0, v1),
					new Vector2(u1, v1),
					new Vector2(u1, v0)
				);
			}

			splineDistance += segmentTravel;
		}

		if (BridgeCloseCaps)
		{
			AddBridgeCap(polygonMesh, vertices, positions, 0, verticesPerFrame, _Material, _TextureRepeat, _Frames[0].Rotation.Right, _Frames[0].Rotation.Up, _IsStartCap: true);
			AddBridgeCap(polygonMesh, vertices, positions, (frameCount - 1) * verticesPerFrame, verticesPerFrame, _Material, _TextureRepeat, _Frames[frameCount - 1].Rotation.Right, _Frames[frameCount - 1].Rotation.Up, _IsStartCap: false);
		}

		CreateBridgeChild(_Name, polygonMesh);

		if (Pillars)
			CreateBridgePillars($"{_Name}_Pillars", _Material, _Frames, bottomHeight, _TextureRepeat);
	}



	private void CreateBridgePillars(string _Name, Material _Material, Transform[] _Frames, float _BridgeBottomHeight, float _TextureRepeat)
	{
		if (_Frames.Length < 2)
			return;

		var pillarHeight = Math.Max(1.0f, BridgePillarHeight);
		var halfSize = Math.Max(1.0f, BridgePillarSize) * 0.5f;
		var spacing = Math.Max(1.0f, BridgePillarSpacing);

		var sampledFrames = new List<(Transform frame, float distance)>(_Frames.Length);
		var totalDistance = 0.0f;
		sampledFrames.Add((_Frames[0], 0.0f));

		for (var i = 1; i < _Frames.Length; i++)
		{
			totalDistance += Vector3.DistanceBetween(_Frames[i - 1].Position, _Frames[i].Position);
			sampledFrames.Add((_Frames[i], totalDistance));
		}

		if (totalDistance <= 0.0f)
			return;

		var polygonMesh = new PolygonMesh();
		var pillarDistances = new List<float>();

		if (totalDistance <= spacing)
		{
			pillarDistances.Add(totalDistance * 0.5f);
		}
		else
		{
			for (var distance = spacing * 0.5f; distance < totalDistance; distance += spacing)
				pillarDistances.Add(distance);
		}

		if (pillarDistances.Count == 0)
			return;

		foreach (var distance in pillarDistances)
		{
			var frame = InterpolateFrameAtDistance(sampledFrames, distance);
			var pillarUp = BridgePillarsKeepVertical ? Vector3.Up : frame.Rotation.Up;
			var pillarForward = BridgePillarsKeepVertical ? frame.Rotation.Forward.WithZ(0).Normal : frame.Rotation.Forward;

			if (pillarForward.IsNearZeroLength)
				pillarForward = Vector3.Forward;

			var pillarRight = Vector3.Cross(pillarForward, pillarUp).Normal;

			if (pillarRight.IsNearZeroLength)
				pillarRight = Vector3.Right;

			pillarForward = Vector3.Cross(pillarUp, pillarRight).Normal;

			var pillarTopOffset = _BridgeBottomHeight + (BridgePillarsKeepVertical ? BridgePillarInset : 0.0f);
			var topCenter = frame.Position + pillarUp * pillarTopOffset;

			if (BridgePillarType == BridgePillarShape.Cylinder)
				AddRoundBridgePillar(polygonMesh, _Material, topCenter, pillarRight, pillarForward, pillarUp, halfSize, pillarHeight, _TextureRepeat);
			else
				AddSquareBridgePillar(polygonMesh, _Material, topCenter, pillarRight, pillarForward, pillarUp, halfSize, pillarHeight, _TextureRepeat);
		}

		CreateBridgeChild(_Name, polygonMesh);
	}



	private static void AddSquareBridgePillar(PolygonMesh _PolygonMesh, Material _Material, Vector3 _TopCenter, Vector3 _Right, Vector3 _Forward, Vector3 _Up, float _HalfSize, float _Height, float _TextureRepeat)
	{
		var topCorners = new[]
		{
			_TopCenter - _Right * _HalfSize - _Forward * _HalfSize,
			_TopCenter + _Right * _HalfSize - _Forward * _HalfSize,
			_TopCenter + _Right * _HalfSize + _Forward * _HalfSize,
			_TopCenter - _Right * _HalfSize + _Forward * _HalfSize
		};

		var bottomCorners = new Vector3[4];

		for (var i = 0; i < 4; i++)
			bottomCorners[i] = topCorners[i] - _Up * _Height;

		var positions = new Vector3[8];
		Array.Copy(topCorners, 0, positions, 0, 4);
		Array.Copy(bottomCorners, 0, positions, 4, 4);
		var vertices = _PolygonMesh.AddVertices(positions);

		for (var side = 0; side < 4; side++)
		{
			var next = (side + 1) % 4;
			var edgeLength = Vector3.DistanceBetween(topCorners[side], topCorners[next]) / _TextureRepeat;
			var vLength = _Height / _TextureRepeat;

			MeshUtility.AddTexturedQuad(
				_PolygonMesh,
				_Material,
				vertices[side],
				vertices[side + 4],
				vertices[next + 4],
				vertices[next],
				new Vector2(0, 0),
				new Vector2(0, vLength),
				new Vector2(edgeLength, vLength),
				new Vector2(edgeLength, 0)
			);
		}
	}



	private void AddRoundBridgePillar(PolygonMesh _PolygonMesh, Material _Material, Vector3 _TopCenter, Vector3 _Right, Vector3 _Forward, Vector3 _Up, float _Radius, float _Height, float _TextureRepeat)
	{
		var segmentCount = Math.Max(3, BridgePillarRoundSegments);
		var positions = new Vector3[segmentCount * 2];

		for (var i = 0; i < segmentCount; i++)
		{
			var angle = (MathF.PI * 2.0f * i) / segmentCount;
			var radial = _Right * MathF.Cos(angle) + _Forward * MathF.Sin(angle);
			var top = _TopCenter + radial * _Radius;

			positions[i] = top;
			positions[i + segmentCount] = top - _Up * _Height;
		}

		var vertices = _PolygonMesh.AddVertices(positions);
		var circumference = MathF.PI * 2.0f * _Radius;

		for (var side = 0; side < segmentCount; side++)
		{
			var next = (side + 1) % segmentCount;
			var u0 = (circumference * side / segmentCount) / _TextureRepeat;
			var u1 = (circumference * (side + 1) / segmentCount) / _TextureRepeat;
			var v1 = _Height / _TextureRepeat;

			MeshUtility.AddTexturedQuad(
				_PolygonMesh,
				_Material,
				vertices[side],
				vertices[side + segmentCount],
				vertices[next + segmentCount],
				vertices[next],
				new Vector2(u0, 0),
				new Vector2(u0, v1),
				new Vector2(u1, v1),
				new Vector2(u1, 0)
			);
		}
	}



	private static void AddBridgeCap(PolygonMesh _PolygonMesh, VertexHandle[] _Vertices, Vector3[] _Positions, int _StartIndex, int _VerticesPerFrame, Material _Material, float _TextureRepeat, Vector3 _CapRight, Vector3 _CapUp, bool _IsStartCap)
	{
		var remainingIndices = new List<int>(_VerticesPerFrame);
		var capPoints = new Vector2[_VerticesPerFrame];
		var origin = _Positions[_StartIndex];

		for (var i = 0; i < _VerticesPerFrame; i++)
		{
			remainingIndices.Add(i);
			var position = _Positions[_StartIndex + i];
			var local = position - origin;
			capPoints[i] = new Vector2(Vector3.Dot(local, _CapRight), Vector3.Dot(local, _CapUp));
		}

		if (GetSignedArea(capPoints) < 0.0f)
			remainingIndices.Reverse();

		while (remainingIndices.Count > 2)
		{
			var foundEar = false;

			for (var i = 0; i < remainingIndices.Count; i++)
			{
				var previous = remainingIndices[(i - 1 + remainingIndices.Count) % remainingIndices.Count];
				var current = remainingIndices[i];
				var next = remainingIndices[(i + 1) % remainingIndices.Count];

				if (!IsBridgeEar(previous, current, next, remainingIndices, capPoints))
					continue;

				var face = _IsStartCap
					? _PolygonMesh.AddFace(_Vertices[_StartIndex + previous], _Vertices[_StartIndex + current], _Vertices[_StartIndex + next])
					: _PolygonMesh.AddFace(_Vertices[_StartIndex + previous], _Vertices[_StartIndex + next], _Vertices[_StartIndex + current]);

				if (face.IsValid)
				{
					_PolygonMesh.SetFaceMaterial(face, _Material);

					var uvA = capPoints[previous] / _TextureRepeat;
					var uvB = capPoints[current] / _TextureRepeat;
					var uvC = capPoints[next] / _TextureRepeat;

					var uvs = _IsStartCap
						? new List<Vector2> { uvA, uvB, uvC }
						: new List<Vector2> { uvA, uvC, uvB };

					_PolygonMesh.SetFaceTextureCoords(face, uvs);
				}

				remainingIndices.RemoveAt(i);
				foundEar = true;
				break;
			}

			if (foundEar)
				continue;

			break;
		}
	}



	private static float GetSignedArea(Vector2[] _Points)
	{
		var area = 0.0f;

		for (var i = 0; i < _Points.Length; i++)
		{
			var a = _Points[i];
			var b = _Points[(i + 1) % _Points.Length];

			area += (a.x * b.y) - (b.x * a.y);
		}

		return area * 0.5f;
	}



	private static bool IsBridgeEar(int _Previous, int _Current, int _Next, List<int> _Indices, Vector2[] _Points)
	{
		var a = _Points[_Previous];
		var b = _Points[_Current];
		var c = _Points[_Next];

		if (CrossBridge2D(b - a, c - b) <= 0.0f)
			return false;

		foreach (var testIndex in _Indices)
		{
			if (testIndex == _Previous || testIndex == _Current || testIndex == _Next)
				continue;

			if (IsPointInBridgeTriangle(_Points[testIndex], a, b, c))
				return false;
		}

		return true;
	}



	private static float CrossBridge2D(Vector2 _A, Vector2 _B) => _A.x * _B.y - _A.y * _B.x;



	private static bool IsPointInBridgeTriangle(Vector2 _Point, Vector2 _A, Vector2 _B, Vector2 _C)
	{
		var ab = CrossBridge2D(_B - _A, _Point - _A);
		var bc = CrossBridge2D(_C - _B, _Point - _B);
		var ca = CrossBridge2D(_A - _C, _Point - _C);

		var hasNegative = ab < 0.0f || bc < 0.0f || ca < 0.0f;
		var hasPositive = ab > 0.0f || bc > 0.0f || ca > 0.0f;

		return !(hasNegative && hasPositive);
	}



	private void CreateBridgeChild(string _Name, PolygonMesh _PolygonMesh)
	{
		var child = new GameObject(GameObject, true, _Name);
		child.Tags.Add(BridgeTag);

		var meshComponent = child.AddComponent<MeshComponent>();
		meshComponent.Mesh = _PolygonMesh;
		meshComponent.SmoothingAngle = 40.0f;
	}



	/// <summary>
	/// Everything the deck's shape is taken from, boiled down to one value. A spline edit does not reliably reach the
	/// component — see the safety nets in <see cref="SyncSplineSubscription"/> and <see cref="SyncWorldTransform"/> — so
	/// the deck follows a per-frame compare instead of trusting a dirty flag to have been set, the same way
	/// <see cref="RoadNetworkComponent"/> polls the roads it solves rather than waiting to be told they moved.
	/// The flag stays for everything the shape does not depend on, material and pillar settings above all.
	/// </summary>
	private int BridgeSignature
	{
		get
		{
			var transform = WorldTransform;
			var signature = HashCode.Combine(HasBridge, transform.Position, transform.Rotation, transform.Scale, RoadWidth, HasSidewalk ? SidewalkWidth : 0.0f, HasSidewalk ? SidewalkHeight : 0.0f, BridgeEndInset);

			for (var i = 0; i < Spline.PointCount; i++)
			{
				var point = Spline.GetPoint(i);

				signature = HashCode.Combine(signature, point.Position, point.In, point.Out, point.Up, point.Roll, point.Mode, point.Scale);
			}

			return signature;
		}
	}



	private void UpdateBridge()
	{
		// Nothing rebuilds while the game runs, so the per-frame compare below is editor-only work.
		if (SandboxUtility.IsInPlayMode)
			return;

		if (!m_DoesBridgeNeedRebuild && BridgeSignature == m_BuiltBridgeSignature)
			return;

		CreateBridge();

		m_DoesBridgeNeedRebuild = false;
	}



	private void EnsureBridgeMeshExist()
	{
		if (SandboxUtility.IsInPlayMode)
			return;

		if (IsLocked)
			return;

		// Adopting the existing deck's signature keeps opening a scene from rebuilding every bridge in it, which would
		// leave the editor with unsaved changes nobody made.
		if (HasGeneratedMeshChildren(BridgeTag))
		{
			m_BuiltBridgeSignature = BridgeSignature;
			return;
		}

		CreateBridge();
	}



	private void CreateBridge()
	{
		// Recorded before the early-outs so a locked or play-mode road stops asking to be rebuilt every frame.
		m_BuiltBridgeSignature = BridgeSignature;

		if (IsLocked)
			return;

		if (!Scene.IsEditor)
			return;

		RemoveBridge();

		if (!HasBridge)
			return;

		GetSplineFrameData(out var sampledFrames, out var segmentsToKeep);
		var frames = TrimBridgeFrames(segmentsToKeep.Select(index => sampledFrames[index]).ToArray(), BridgeEndInset);
		var totalSegments = frames.Length - 1;

		if (totalSegments <= 0)
			return;

		var roadEdgeOffset = RoadWidth * 0.5f;
		var sidewalkOffset = HasSidewalk ? SidewalkWidth : 0.0f;
		var sidewalkUp = HasSidewalk ? SidewalkHeight : 0.0f;
		var baseInnerOffset = roadEdgeOffset + sidewalkOffset;

		var textureRepeat = Math.Max(1.0f, BridgeTextureRepeat);
		var material = BridgeMaterial ?? Material.Load("materials/dev/reflectivity_50.vmat");

		CreateBridgeMesh("Bridge", material, frames, totalSegments, baseInnerOffset, sidewalkUp, textureRepeat);
	}



	/// <summary>
	/// Cuts the given inset off both ends of the deck. The frames at the cut are interpolated between their neighbours
	/// instead of resampled from the spline, so the deck ends flush with the straight strip the road mesh builds
	/// between the same two frames. An empty result means the two insets meet and there is no deck left to build.
	/// </summary>
	private static Transform[] TrimBridgeFrames(Transform[] _Frames, float _Inset)
	{
		if (_Inset <= 0.0f || _Frames.Length < 2)
			return _Frames;

		var sampledFrames = new List<(Transform frame, float distance)>(_Frames.Length) { (_Frames[0], 0.0f) };
		var totalDistance = 0.0f;

		for (var i = 1; i < _Frames.Length; i++)
		{
			totalDistance += Vector3.DistanceBetween(_Frames[i - 1].Position, _Frames[i].Position);
			sampledFrames.Add((_Frames[i], totalDistance));
		}

		var from = _Inset;
		var to = totalDistance - _Inset;

		if (to - from < BridgeMinimumLength)
			return [];

		var trimmed = new List<Transform> { InterpolateFrameAtDistance(sampledFrames, from) };

		foreach (var (frame, distance) in sampledFrames)
		{
			// Frames that sit right on a cut would only add a degenerate segment next to the interpolated one.
			if (distance > from + BridgeTrimEpsilon && distance < to - BridgeTrimEpsilon)
				trimmed.Add(frame);
		}

		trimmed.Add(InterpolateFrameAtDistance(sampledFrames, to));

		return trimmed.ToArray();
	}



	private void RemoveBridge()
	{
		if (IsLocked)
			return;

		if (!Scene.IsEditor)
			return;

		RemoveGeneratedMeshChildren(BridgeTag);
	}
}
