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

	/// <summary>Shortest piece of arc worth spending a rim point on.</summary>
	private const float MinimumCornerSegmentLength = 24.0f;

	/// <summary>How many rings the surface is stepped into between the middle and the outline.</summary>
	private const int RadialSegments = 3;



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

			AppendCorner(rim, _Junction, arm, next);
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



	/// <summary>
	/// The junction's road surface: rings of quads from the outline in towards the middle. A single fan would span the
	/// whole junction with one flat triangle per outline edge, which puts a crease along every arm's opening the moment
	/// the roads meeting here sit at different heights — the rings let the surface follow
	/// <see cref="RoadJunction.SampleHeight"/> instead and arrive at each arm along the road's own slope.
	/// UVs are world-space planar, the same mapping the road surface uses, so the texture carries across the seam.
	/// </summary>
	public static PolygonMesh BuildRoad(RoadJunction _Junction, List<RoadJunctionRimSample> _Rim, Transform _Origin, Material _Material, float _TextureRepeat)
	{
		var mesh = new PolygonMesh();

		if (_Rim.Count < 3)
			return mesh;

		var repeat = MathF.Max(1.0f, _TextureRepeat);
		var center = _Junction.Center;

		var centerVertex = mesh.AddVertices(_Origin.PointToLocal(center))[0];
		var centerUv = new Vector2(center.x, center.y) / repeat;

		var rings = new HalfEdgeMesh.VertexHandle[RadialSegments][];
		var uvs = new Vector2[RadialSegments][];

		for (var ring = 0; ring < RadialSegments; ring++)
		{
			rings[ring] = new HalfEdgeMesh.VertexHandle[_Rim.Count];
			uvs[ring] = new Vector2[_Rim.Count];

			var t = (float)(ring + 1) / RadialSegments;

			for (var i = 0; i < _Rim.Count; i++)
			{
				var point = Vector3.Lerp(center, _Rim[i].Inner, t);

				// The outermost ring is the outline itself and has to stay on it to the last decimal — that edge is
				// shared with the road strip that ends there.
				point = ring == RadialSegments - 1 ? _Rim[i].Inner : point.WithZ(_Junction.SampleHeight(point));

				rings[ring][i] = mesh.AddVertices(_Origin.PointToLocal(point))[0];
				uvs[ring][i] = new Vector2(point.x, point.y) / repeat;
			}
		}

		for (var i = 0; i < _Rim.Count; i++)
		{
			var next = (i + 1) % _Rim.Count;

			MeshUtility.AddTexturedTriangle(mesh, _Material, centerVertex, rings[0][i], rings[0][next], centerUv, uvs[0][i], uvs[0][next]);

			for (var ring = 0; ring < RadialSegments - 1; ring++)
			{
				MeshUtility.AddTexturedQuad(mesh, _Material,
					rings[ring][i], rings[ring + 1][i], rings[ring + 1][next], rings[ring][next],
					uvs[ring][i], uvs[ring + 1][i], uvs[ring + 1][next], uvs[ring][next]);
			}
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
	/// The stop lines the arms bring with them: one bar across the lanes entering the junction, lying on the junction's
	/// own surface just inside the arm's opening. A junction has no markings of its own — it draws what the roads meeting
	/// here define, so an arm whose road has no stop line simply contributes nothing.
	/// </summary>
	public static PolygonMesh BuildStopLines(RoadJunction _Junction, Transform _Origin)
	{
		var mesh = new PolygonMesh();

		foreach (var arm in _Junction.Arms)
			AppendStopLine(mesh, _Junction, arm, _Origin);

		return mesh;
	}



	/// <summary>True when this arm's road asks for a stop line and there are lanes arriving here to draw it across.</summary>
	public static bool HasStopLine(RoadJunctionArm _Arm)
	{
		return _Arm.Road.IsValid()
			&& _Arm.Road.StopLineDefinition.IsValid()
			&& _Arm.Road.StopLineWidth > 0.0f
			&& _Arm.Road.TryGetIncomingLaneSpan(_Arm.Forward, out _, out _);
	}



	private static void AppendStopLine(PolygonMesh _Mesh, RoadJunction _Junction, RoadJunctionArm _Arm, Transform _Origin)
	{
		var road = _Arm.Road;

		if (!road.IsValid() || !road.StopLineDefinition.IsValid() || road.StopLineWidth <= 0.0f)
			return;

		if (!road.TryGetIncomingLaneSpan(_Arm.Forward, out var from, out var to))
			return;

		// CutDirection leads away from the junction, so stepping against it walks the bar inwards from the opening.
		var near = _Arm.CutFrame.Position - _Arm.CutDirection * road.StopLineSetback;
		var far = near - _Arm.CutDirection * road.StopLineWidth;

		var up = _Arm.CutFrame.Rotation.Up;

		// Wound so the face comes out level with the surface below it: Right and CutDirection are both flipped together
		// for an arm running back down its spline, which leaves this order the same way up on either side of a road.
		Vector3[] corners =
		[
			near + _Arm.Right * to,
			near + _Arm.Right * from,
			far + _Arm.Right * from,
			far + _Arm.Right * to
		];

		var vertices = new HalfEdgeMesh.VertexHandle[corners.Length];

		for (var i = 0; i < corners.Length; i++)
		{
			// Lifted off the junction the same distance the road lifts its own lines, so the two meet at the seam.
			var point = corners[i].WithZ(_Junction.SampleHeight(corners[i])) + up * road.LineSurfaceOffset;

			vertices[i] = _Mesh.AddVertices(_Origin.PointToLocal(point))[0];
		}

		var material = road.StopLineDefinition.Material ?? Material.Load("materials/default.vmat");

		MeshUtility.AddTexturedQuad(_Mesh, material,
			vertices[0], vertices[1], vertices[2], vertices[3],
			new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1));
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



	private static void AppendCorner(List<RoadJunctionRimSample> _Rim, RoadJunction _Junction, RoadJunctionArm _Left, RoadJunctionArm _Right)
	{
		foreach (var sample in BuildCornerArc(_Junction, _Left, _Right))
		{
			// The arc's first point sits on the arm's own edge, so it lands on the sample already added for it.
			if (_Rim.Count > 0 && IsSamePoint(_Rim[^1].Inner, sample.Inner))
				continue;

			_Rim.Add(sample);
		}
	}



	/// <summary>
	/// The fillet between two neighbouring arms, running from <paramref name="_Left"/>'s edge round to
	/// <paramref name="_Right"/>'s. The outer edge follows the fillet circle and the road edge runs concentric to it, one
	/// sidewalk width further in — that is what makes the kerb keep its width round the bend. The two arms can carry
	/// different sidewalks, so the offset eases from one to the other along the arc.
	/// Empty when the arms have no corner between them; the outline then closes with a straight edge.
	/// The blocks around the junction take their corners from here too, which is why this is worth having on its own —
	/// a block's outline has to be the same curve the kerb is built on, to the last decimal.
	/// </summary>
	public static List<RoadJunctionRimSample> BuildCornerArc(RoadJunction _Junction, RoadJunctionArm _Left, RoadJunctionArm _Right)
	{
		var arc = new List<RoadJunctionRimSample>();

		if (!RoadJunctionSolver.TrySolveCorner(_Left, _Right, out var corner))
			return arc;

		var start = -corner.LeftNormal;

		var steps = GetCornerSegments(corner);

		for (var i = 0; i <= steps; i++)
		{
			var t = (float)i / steps;

			// Clockwise. The outline itself runs counter-clockwise around the junction, but the fillet centre sits outside
			// it in the block, so the arc turns the other way — the two directions are opposite by construction. Sweeping
			// counter-clockwise here takes the long way round the circle and throws the corner out into the block.
			var direction = Rotation.FromAxis(Vector3.Up, -(corner.Sweep * t).RadianToDegree()) * start;

			var sidewalkWidth = MathX.Lerp(_Left.SidewalkWidth, _Right.SidewalkWidth, t);

			var outer = corner.Center + direction * corner.Radius;
			var inner = corner.Center + direction * (corner.Radius + sidewalkWidth);

			// Both edges of the kerb take their height from the road edge, so the corner keeps a level cross-section
			// instead of tipping sideways wherever the blended surface falls away towards the block.
			var height = _Junction.SampleHeight(inner);

			arc.Add(new RoadJunctionRimSample
			{
				Inner = inner.WithZ(height),
				Outer = outer.WithZ(height),
				Up = Vector3.Lerp(_Left.CutFrame.Rotation.Up, _Right.CutFrame.Rotation.Up, t).Normal,
				SidewalkHeight = MathX.Lerp(_Left.SidewalkHeight, _Right.SidewalkHeight, t),
				Bevel = MathX.Lerp(_Left.SidewalkBevel, _Right.SidewalkBevel, t),
				SidewalkToNext = true
			});
		}

		return arc;
	}



	/// <summary>
	/// How finely the fillet is walked. Ten degrees a step keeps a wide corner round, but the tip of a sharp block is
	/// rounded with a radius of only a few units — there the same ten degrees would spend a dozen rim points on an inch
	/// of arc, and every one of them costs the surface another sliver triangle, so the step has a length floor as well.
	/// </summary>
	private static int GetCornerSegments(RoadJunctionCorner _Corner)
	{
		var byAngle = (int)MathF.Ceiling(_Corner.Sweep.RadianToDegree() / CornerDegreesPerSegment);
		var byLength = (int)MathF.Ceiling(_Corner.Sweep * _Corner.Radius / MinimumCornerSegmentLength);

		return Math.Max(1, Math.Min(byAngle, byLength));
	}
}
