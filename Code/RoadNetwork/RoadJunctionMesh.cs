using System;
using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// One point on the junction's outline. <see cref="Inner"/> is the road edge and <see cref="Outer"/> the outer edge of
/// the sidewalk, both at road level — exactly the two points a road's own cross-section has on one side, so an arm's
/// first sample lines up with the trimmed road it continues.
/// </summary>
public readonly struct RoadJunctionRimSample
{
	public Vector3 Inner { get; init; }
	public Vector3 Outer { get; init; }
	public Vector3 Up { get; init; }
	public float SidewalkHeight { get; init; }
	public float Bevel { get; init; }

	/// <summary>False across an arm's opening, where the road carries on and there is no kerb to build.</summary>
	public bool SidewalkToNext { get; init; }

	public Vector3 Outward => (Outer - Inner).IsNearZeroLength ? Vector3.Zero : (Outer - Inner).Normal;
	public Vector3 InnerTop => Inner + Outward * Bevel + Up * SidewalkHeight;
	public Vector3 OuterTop => Outer + Up * SidewalkHeight;
}

/// <summary>
/// Builds the surfaces that fill a solved junction. The outline is walked once, counter-clockwise: across each arm's
/// opening, then round the fillet into the next arm. The road is a fan over that outline and the sidewalk is the ring
/// between its two edges, skipped wherever an arm leaves.
/// </summary>
public static class RoadJunctionMesh
{
	private const float CornerDegreesPerSegment = 10.0f;



	public static List<RoadJunctionRimSample> BuildRim(RoadJunction _Junction)
	{
		var rim = new List<RoadJunctionRimSample>();
		var arms = _Junction.Arms;

		for (var i = 0; i < arms.Count; i++)
		{
			var arm = arms[i];
			var next = arms[(i + 1) % arms.Count];

			AddOpeningStart(rim, CreateArmSample(arm, 1.0f, false));
			rim.Add(CreateArmSample(arm, -1.0f, true));

			AppendCorner(rim, arm, next, _Junction.CornerRadius);
		}

		// The loop closes on itself, so the last fillet can land on the point the first arm already started from.
		if (rim.Count > 2 && IsSamePoint(rim[^1].Inner, rim[0].Inner))
			rim.RemoveAt(rim.Count - 1);

		return rim;
	}



	/// <summary>
	/// Starts an arm's opening. Whenever both of an arm's corners push it back equally far — every symmetrical junction —
	/// the fillet before it ends exactly on this point. It is then already on the outline and only needs its kerb turned
	/// off; appending a copy would leave a zero-area sliver at every corner for the shading to trip over.
	/// </summary>
	private static void AddOpeningStart(List<RoadJunctionRimSample> _Rim, RoadJunctionRimSample _Sample)
	{
		if (_Rim.Count > 0 && IsSamePoint(_Rim[^1].Inner, _Sample.Inner))
		{
			_Rim[^1] = _Rim[^1] with { SidewalkToNext = false };
			return;
		}

		_Rim.Add(_Sample);
	}



	private static bool IsSamePoint(Vector3 _A, Vector3 _B)
	{
		return (_A - _B).LengthSquared < 0.01f;
	}



	public static PolygonMesh BuildRoad(List<RoadJunctionRimSample> _Rim, Vector3 _Center, Transform _Origin, Material _Material, float _TextureRepeat)
	{
		var mesh = new PolygonMesh();

		if (_Rim.Count < 3)
			return mesh;

		var repeat = MathF.Max(1.0f, _TextureRepeat);
		var centerVertex = mesh.AddVertices(_Origin.PointToLocal(_Center))[0];
		var centerUv = new Vector2(_Center.x, _Center.y) / repeat;

		var vertices = new HalfEdgeMesh.VertexHandle[_Rim.Count];
		var uvs = new Vector2[_Rim.Count];

		for (var i = 0; i < _Rim.Count; i++)
		{
			vertices[i] = mesh.AddVertices(_Origin.PointToLocal(_Rim[i].Inner))[0];
			uvs[i] = new Vector2(_Rim[i].Inner.x, _Rim[i].Inner.y) / repeat;
		}

		// World-space planar UVs, the same mapping the road surface uses, so the texture carries across the seam.
		for (var i = 0; i < _Rim.Count; i++)
		{
			var next = (i + 1) % _Rim.Count;

			MeshUtility.AddTexturedTriangle(mesh, _Material, centerVertex, vertices[i], vertices[next], centerUv, uvs[i], uvs[next]);
		}

		return mesh;
	}



	public static PolygonMesh BuildSidewalk(List<RoadJunctionRimSample> _Rim, Transform _Origin, Material _Material, float _TextureRepeat)
	{
		var mesh = new PolygonMesh();

		if (_Rim.Count < 3)
			return mesh;

		var repeat = MathF.Max(1.0f, _TextureRepeat);
		var vertices = new HalfEdgeMesh.VertexHandle[_Rim.Count][];

		for (var i = 0; i < _Rim.Count; i++)
		{
			var sample = _Rim[i];

			vertices[i] = mesh.AddVertices(
				_Origin.PointToLocal(sample.Inner),
				_Origin.PointToLocal(sample.Outer),
				_Origin.PointToLocal(sample.InnerTop),
				_Origin.PointToLocal(sample.OuterTop));
		}

		var travelled = 0.0f;

		for (var i = 0; i < _Rim.Count; i++)
		{
			var next = (i + 1) % _Rim.Count;

			var a = _Rim[i];
			var b = _Rim[next];

			var v0 = travelled / repeat;
			travelled += Vector3.DistanceBetween(a.Outer, b.Outer);
			var v1 = travelled / repeat;

			if (!a.SidewalkToNext)
				continue;

			var height = a.SidewalkHeight / repeat;
			var bevelV = new Vector2(a.Bevel, a.SidewalkHeight).Length / repeat;

			// The outline runs counter-clockwise, so the block is on its right — the same way round as a road's right-hand
			// sidewalk, which is where the winding and UV layout below come from.
			MeshUtility.AddTexturedQuad(mesh, _Material,
				vertices[i][2], vertices[i][3], vertices[next][3], vertices[next][2],
				new Vector2(0, v0), new Vector2(1, v0), new Vector2(1, v1), new Vector2(0, v1));

			MeshUtility.AddTexturedQuad(mesh, _Material,
				vertices[i][0], vertices[i][2], vertices[next][2], vertices[next][0],
				new Vector2(bevelV, v0), new Vector2(0, v0), new Vector2(0, v1), new Vector2(bevelV, v1));

			MeshUtility.AddTexturedQuad(mesh, _Material,
				vertices[i][1], vertices[next][1], vertices[next][3], vertices[i][3],
				new Vector2(1 - height, 1 - v0), new Vector2(1 - height, 1 - v1), new Vector2(1, 1 - v1), new Vector2(1, 1 - v0));
		}

		return mesh;
	}



	/// <summary>
	/// One edge of an arm's opening. <paramref name="_Side"/> is +1 for the arm's right-hand edge and −1 for its left,
	/// which is the order the outline needs: it arrives from the previous corner on the right and leaves on the left.
	/// </summary>
	private static RoadJunctionRimSample CreateArmSample(RoadJunctionArm _Arm, float _Side, bool _SidewalkToNext)
	{
		var lateral = _Arm.Right * _Side;
		var position = _Arm.CutFrame.Position;

		return new RoadJunctionRimSample
		{
			Inner = position + lateral * _Arm.HalfRoadWidth,
			Outer = position + lateral * (_Arm.HalfRoadWidth + _Arm.SidewalkWidth),
			Up = _Arm.CutFrame.Rotation.Up,
			SidewalkHeight = _Arm.SidewalkHeight,
			Bevel = _Arm.SidewalkBevel,
			SidewalkToNext = _SidewalkToNext
		};
	}



	/// <summary>
	/// Walks the fillet between two neighbouring arms. The outer edge follows the fillet circle and the road edge runs
	/// concentric to it, one sidewalk width further in — that is what makes the kerb keep its width round the bend. The
	/// two arms can carry different sidewalks, so the offset eases from one to the other along the arc.
	/// Nothing is appended when the arms have no corner between them; the outline then closes with a straight edge.
	/// </summary>
	private static void AppendCorner(List<RoadJunctionRimSample> _Rim, RoadJunctionArm _Left, RoadJunctionArm _Right, float _Radius)
	{
		if (!RoadJunctionSolver.TrySolveCorner(_Left, _Right, _Radius, out var corner))
			return;

		var start = -corner.LeftNormal;
		var leftHeight = _Left.CutFrame.Position.z;
		var rightHeight = _Right.CutFrame.Position.z;

		var steps = Math.Max(1, (int)MathF.Ceiling(corner.Sweep.RadianToDegree() / CornerDegreesPerSegment));

		for (var i = 0; i <= steps; i++)
		{
			var t = (float)i / steps;

			// Clockwise. The outline itself runs counter-clockwise around the junction, but the fillet centre sits outside
			// it in the block, so the arc turns the other way — the two directions are opposite by construction. Sweeping
			// counter-clockwise here takes the long way round the circle and throws the corner out into the block.
			var direction = Rotation.FromAxis(Vector3.Up, -(corner.Sweep * t).RadianToDegree()) * start;

			var sidewalkWidth = MathX.Lerp(_Left.SidewalkWidth, _Right.SidewalkWidth, t);
			var height = MathX.Lerp(leftHeight, rightHeight, t);

			var outer = corner.Center + direction * corner.Radius;
			var inner = corner.Center + direction * (corner.Radius + sidewalkWidth);

			// The arc's first point sits on the arm's own edge, so it lands on the sample just added for it.
			if (i == 0 && _Rim.Count > 0 && IsSamePoint(_Rim[^1].Inner, inner.WithZ(height)))
				continue;

			_Rim.Add(new RoadJunctionRimSample
			{
				Inner = inner.WithZ(height),
				Outer = outer.WithZ(height),
				Up = Vector3.Lerp(_Left.CutFrame.Rotation.Up, _Right.CutFrame.Rotation.Up, t).Normal,
				SidewalkHeight = MathX.Lerp(_Left.SidewalkHeight, _Right.SidewalkHeight, t),
				Bevel = MathX.Lerp(_Left.SidewalkBevel, _Right.SidewalkBevel, t),
				SidewalkToNext = true
			});
		}
	}
}
