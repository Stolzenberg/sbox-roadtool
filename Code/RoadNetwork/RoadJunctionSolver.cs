using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace RedSnail.RoadTool;

public readonly struct RoadJunctionSettings
{
	/// <summary>Roads whose centerlines cross but sit further apart than this in Z pass over each other instead of meeting.</summary>
	public float HeightTolerance { get; init; }

	/// <summary>Extra slack on top of a road's paved half width before a road end counts as touching it.</summary>
	public float ConnectTolerance { get; init; }

	/// <summary>Corner fillet radius, or 0 to derive one from the junction's narrowest arm.</summary>
	public float CornerRadius { get; init; }
}

/// <summary>
/// Turns the road splines in a scene into junctions. It looks for three things: splines that cross, a road end that
/// lands inside another road's paved width, and two road ends that meet head on. Every hit is a point where roads
/// overlap, and hits that sit close enough together collapse into a single junction — that is what makes three or four
/// roads converging on one spot come out as one intersection instead of a pile of overlapping ones.
/// </summary>
public static class RoadJunctionSolver
{
	/// <summary>Below this the arms point straight away from each other and their edges are parallel — no corner to round.</summary>
	private const float MinimumSweepDegrees = 5.0f;

	/// <summary>Above this the arms lie almost on top of each other; a fillet there would be a spike, so we skip it.</summary>
	private const float MaximumSweepDegrees = 175.0f;

	/// <summary>How many centerline segments share one bounding box in the coarse pass.</summary>
	private const int SegmentsPerBlock = 16;

	/// <summary>A road prepared for intersection tests: its centerline in world space plus the bounds to reject pairs with.</summary>
	private sealed class RoadSampling
	{
		public RoadComponent Road { get; init; }
		public Transform[] Frames { get; init; }
		public float Length { get; init; }
		public float Spacing { get; init; }
		public float TotalHalfWidth { get; init; }
		public BBox Bounds { get; init; }

		/// <summary>
		/// The centerline chopped into blocks of consecutive segments with a bounding box each. Testing block against
		/// block first is what keeps the solve cheap enough to run while a road is being dragged — without it two long
		/// roads whose bounds overlap would cost a full segment-by-segment sweep every frame.
		/// </summary>
		public List<(int From, int To, BBox Bounds)> Blocks { get; init; }
	}

	/// <summary>One road's share of an overlap: where along its spline the overlap sits.</summary>
	private sealed class JunctionAnchor
	{
		public RoadSampling Road { get; init; }
		public float Distance { get; init; }
		public Vector3 Point { get; init; }
		public int Cluster { get; set; }
	}



	public static List<RoadJunction> Solve(Scene _Scene, RoadJunctionSettings _Settings)
	{
		var roads = CollectRoads(_Scene);
		var anchors = new List<JunctionAnchor>();

		for (var i = 0; i < roads.Count; i++)
		{
			for (var j = i + 1; j < roads.Count; j++)
			{
				if (!roads[i].Bounds.Overlaps(roads[j].Bounds))
					continue;

				CollectCrossings(roads[i], roads[j], _Settings, anchors);
				CollectEndConnections(roads[i], roads[j], _Settings, anchors);
				CollectEndConnections(roads[j], roads[i], _Settings, anchors);
				CollectMeetingEnds(roads[i], roads[j], _Settings, anchors);
			}
		}

		return BuildJunctions(anchors, _Settings);
	}



	private static List<RoadSampling> CollectRoads(Scene _Scene)
	{
		var roads = new List<RoadSampling>();

		if (!_Scene.IsValid())
			return roads;

		foreach (var road in _Scene.GetAll<RoadComponent>())
		{
			if (!road.IsValid() || !road.Active || road.ExcludeFromJunctions)
				continue;

			if (road.Spline is null || road.Spline.Length <= 1.0f)
				continue;

			var frames = road.GetWorldFrames();

			if (frames.Length < 2)
				continue;

			var bounds = BBox.FromPoints(frames.Select(frame => frame.Position));

			roads.Add(new RoadSampling
			{
				Road = road,
				Frames = frames,
				Length = road.Spline.Length,
				Spacing = road.Spline.Length / (frames.Length - 1),
				TotalHalfWidth = road.TotalHalfWidth,
				Bounds = bounds.Grow(road.TotalHalfWidth),
				Blocks = BuildBlocks(frames)
			});
		}

		return roads;
	}



	private static List<(int From, int To, BBox Bounds)> BuildBlocks(Transform[] _Frames)
	{
		var blocks = new List<(int From, int To, BBox Bounds)>();
		var segmentCount = _Frames.Length - 1;

		for (var from = 0; from < segmentCount; from += SegmentsPerBlock)
		{
			var to = Math.Min(from + SegmentsPerBlock, segmentCount) - 1;
			var bounds = BBox.FromPositionAndSize(_Frames[from].Position, 0.0f);

			for (var i = from; i <= to + 1; i++)
				bounds = bounds.AddPoint(_Frames[i].Position);

			blocks.Add((from, to, bounds));
		}

		return blocks;
	}



	/// <summary>Splines that genuinely cross in plan view — the classic four-way.</summary>
	private static void CollectCrossings(RoadSampling _A, RoadSampling _B, RoadJunctionSettings _Settings, List<JunctionAnchor> _Anchors)
	{
		foreach (var blockA in _A.Blocks)
		{
			foreach (var blockB in _B.Blocks)
			{
				if (!blockA.Bounds.Overlaps(blockB.Bounds))
					continue;

				CollectCrossings(_A, _B, blockA, blockB, _Settings, _Anchors);
			}
		}
	}



	private static void CollectCrossings(RoadSampling _A, RoadSampling _B, (int From, int To, BBox Bounds) _BlockA, (int From, int To, BBox Bounds) _BlockB, RoadJunctionSettings _Settings, List<JunctionAnchor> _Anchors)
	{
		for (var i = _BlockA.From; i <= _BlockA.To; i++)
		{
			var a0 = _A.Frames[i].Position;
			var a1 = _A.Frames[i + 1].Position;

			for (var j = _BlockB.From; j <= _BlockB.To; j++)
			{
				var b0 = _B.Frames[j].Position;
				var b1 = _B.Frames[j + 1].Position;

				if (!TryIntersectSegments(a0, a1, b0, b1, out var tA, out var tB))
					continue;

				var pointA = Vector3.Lerp(a0, a1, tA);
				var pointB = Vector3.Lerp(b0, b1, tB);

				// A bridge crossing over a road shares a spot on the map but not a junction.
				if (MathF.Abs(pointA.z - pointB.z) > _Settings.HeightTolerance)
					continue;

				var point = (pointA + pointB) * 0.5f;

				_Anchors.Add(new JunctionAnchor { Road = _A, Distance = (i + tA) * _A.Spacing, Point = point });
				_Anchors.Add(new JunctionAnchor { Road = _B, Distance = (j + tB) * _B.Spacing, Point = point });
			}
		}
	}



	/// <summary>A T-junction: <paramref name="_A"/> stops inside the paved width of <paramref name="_B"/>.</summary>
	private static void CollectEndConnections(RoadSampling _A, RoadSampling _B, RoadJunctionSettings _Settings, List<JunctionAnchor> _Anchors)
	{
		float[] endDistances = [0.0f, _A.Length];

		foreach (var endDistance in endDistances)
		{
			var end = endDistance <= 0.0f ? _A.Frames[0].Position : _A.Frames[^1].Position;

			if (!TryFindClosestPoint(_B, end, out var closest, out var distanceAlong))
				continue;

			if (Distance2D(end, closest) > _B.TotalHalfWidth + _Settings.ConnectTolerance)
				continue;

			if (MathF.Abs(end.z - closest.z) > _Settings.HeightTolerance)
				continue;

			_Anchors.Add(new JunctionAnchor { Road = _A, Distance = endDistance, Point = end });
			_Anchors.Add(new JunctionAnchor { Road = _B, Distance = distanceAlong, Point = closest });
		}
	}



	/// <summary>
	/// Two road ends stopping short of each other. They only weld when they actually face each other — without that
	/// check two roads running side by side would fuse their ends together just because they happen to line up.
	/// </summary>
	private static void CollectMeetingEnds(RoadSampling _A, RoadSampling _B, RoadJunctionSettings _Settings, List<JunctionAnchor> _Anchors)
	{
		var reach = _Settings.ConnectTolerance + (_A.TotalHalfWidth + _B.TotalHalfWidth) * 0.5f;

		float[] endsA = [0.0f, _A.Length];
		float[] endsB = [0.0f, _B.Length];

		foreach (var distanceA in endsA)
		{
			foreach (var distanceB in endsB)
			{
				var pointA = distanceA <= 0.0f ? _A.Frames[0].Position : _A.Frames[^1].Position;
				var pointB = distanceB <= 0.0f ? _B.Frames[0].Position : _B.Frames[^1].Position;

				if (Distance2D(pointA, pointB) > reach)
					continue;

				if (MathF.Abs(pointA.z - pointB.z) > _Settings.HeightTolerance)
					continue;

				var outwardA = GetOutwardDirection(_A, distanceA);
				var outwardB = GetOutwardDirection(_B, distanceB);

				if (Vector3.Dot(outwardA, outwardB) > -0.5f)
					continue;

				_Anchors.Add(new JunctionAnchor { Road = _A, Distance = distanceA, Point = pointA });
				_Anchors.Add(new JunctionAnchor { Road = _B, Distance = distanceB, Point = pointB });
			}
		}
	}



	/// <summary>
	/// Groups the overlaps into junctions. Two overlaps belong together when they sit within the paved widths of the
	/// roads involved — close enough that separate intersections would be building on top of each other anyway.
	/// </summary>
	private static List<RoadJunction> BuildJunctions(List<JunctionAnchor> _Anchors, RoadJunctionSettings _Settings)
	{
		var clusters = ClusterAnchors(_Anchors);
		var junctions = new List<RoadJunction>();

		foreach (var cluster in clusters)
		{
			var junction = BuildJunction(cluster, _Settings);

			if (junction is not null)
				junctions.Add(junction);
		}

		return junctions;
	}



	private static List<List<JunctionAnchor>> ClusterAnchors(List<JunctionAnchor> _Anchors)
	{
		for (var i = 0; i < _Anchors.Count; i++)
			_Anchors[i].Cluster = i;

		for (var i = 0; i < _Anchors.Count; i++)
		{
			for (var j = i + 1; j < _Anchors.Count; j++)
			{
				var reach = _Anchors[i].Road.TotalHalfWidth + _Anchors[j].Road.TotalHalfWidth;

				if (Distance2D(_Anchors[i].Point, _Anchors[j].Point) > reach)
					continue;

				MergeClusters(_Anchors, _Anchors[i].Cluster, _Anchors[j].Cluster);
			}
		}

		return _Anchors.GroupBy(anchor => anchor.Cluster).Select(group => group.ToList()).ToList();
	}



	private static void MergeClusters(List<JunctionAnchor> _Anchors, int _From, int _To)
	{
		if (_From == _To)
			return;

		foreach (var anchor in _Anchors)
		{
			if (anchor.Cluster == _From)
				anchor.Cluster = _To;
		}
	}



	private static RoadJunction BuildJunction(List<JunctionAnchor> _Cluster, RoadJunctionSettings _Settings)
	{
		var junction = new RoadJunction();

		foreach (var group in _Cluster.GroupBy(anchor => anchor.Road))
		{
			var road = group.Key;
			var distance = group.Average(anchor => anchor.Distance);

			AddArms(junction, road, distance);
		}

		if (junction.Arms.Count < 2)
			return null;

		junction.Arms.Sort((a, b) => a.Angle.CompareTo(b.Angle));
		junction.CornerRadius = _Settings.CornerRadius > 0.0f ? _Settings.CornerRadius : GetAutoCornerRadius(junction);

		junction.Key = BuildKey(junction);

		Finalise(junction);

		return junction;
	}



	/// <summary>
	/// A kerb corner about as deep as the pavement is wide reads right and keeps the junction close to the size of the
	/// roads forming it. The radius is not free: every unit of it pushes all the arms another unit back, because an arm
	/// can only go back to being straight road once the fillet has run out. Roads with no sidewalk get a small fraction
	/// of their width instead.
	/// </summary>
	private static float GetAutoCornerRadius(RoadJunction _Junction)
	{
		var radius = float.MaxValue;

		foreach (var arm in _Junction.Arms)
			radius = MathF.Min(radius, arm.SidewalkWidth > 0.0f ? arm.SidewalkWidth : arm.HalfRoadWidth * 0.25f);

		return radius;
	}



	/// <summary>
	/// Adds the arms a road contributes at <paramref name="_Distance"/>: one for each side that still has road on it.
	/// A road whose end sits within its own paved width of the junction has nothing left to leave on that side, so it
	/// gets a single arm and the whole stub is swallowed by the intersection.
	/// </summary>
	private static void AddArms(RoadJunction _Junction, RoadSampling _Road, float _Distance)
	{
		if (_Distance > _Road.TotalHalfWidth)
			_Junction.Arms.Add(CreateArm(_Road, _Distance, false));

		if (_Distance < _Road.Length - _Road.TotalHalfWidth)
			_Junction.Arms.Add(CreateArm(_Road, _Distance, true));
	}



	private static RoadJunctionArm CreateArm(RoadSampling _Road, float _Distance, bool _Forward)
	{
		var frame = _Road.Road.GetWorldFrameAtDistance(_Road.Frames, _Distance);
		var forward = frame.Rotation.Forward;
		var direction = Flatten(_Forward ? forward : -forward);

		return new RoadJunctionArm
		{
			Road = _Road.Road,
			WorldFrames = _Road.Frames,
			SplineDistance = _Distance,
			Forward = _Forward,
			Origin = frame.Position,
			Direction = direction,
			Angle = MathF.Atan2(direction.y, direction.x),
			HalfRoadWidth = _Road.Road.RoadWidth * 0.5f,
			SidewalkWidth = _Road.Road.HasSidewalkSurface ? _Road.Road.SidewalkWidth : 0.0f,
			SidewalkHeight = _Road.Road.HasSidewalkSurface ? _Road.Road.SidewalkHeight : 0.0f,
			SidewalkBevel = _Road.Road.HasSidewalkSurface ? _Road.Road.SidewalkCurbBevel : 0.0f
		};
	}



	/// <summary>
	/// Pushes every arm back far enough to clear its neighbours. Each pair of neighbouring arms forms a corner where
	/// their outer edges meet; rounding that corner off with the fillet radius gives the point each arm has to stop at,
	/// and an arm takes the further of the two corners it belongs to.
	/// Public because changing a junction's corner radius moves every cut with it, so an override has to re-run this.
	/// </summary>
	public static void Finalise(RoadJunction _Junction)
	{
		var arms = _Junction.Arms;

		foreach (var arm in arms)
			arm.CutDistance = 0.0f;

		for (var i = 0; i < arms.Count; i++)
		{
			var current = arms[i];
			var next = arms[(i + 1) % arms.Count];

			if (!TrySolveCorner(current, next, _Junction.CornerRadius, out var corner))
				continue;

			current.CutDistance = MathF.Max(current.CutDistance, corner.LeftCut);
			next.CutDistance = MathF.Max(next.CutDistance, corner.RightCut);
		}

		foreach (var arm in arms)
			ApplyCut(arm);

		var center = new Vector3(arms.Average(arm => arm.CutFrame.Position.x), arms.Average(arm => arm.CutFrame.Position.y), 0.0f);

		// The middle sits on the surface the arms describe rather than at their average height, so a junction between
		// roads on a grade keeps the grade running through it instead of levelling off and stepping back up.
		_Junction.Center = center.WithZ(_Junction.SampleHeight(center));
	}



	private static void ApplyCut(RoadJunctionArm _Arm)
	{
		// Never cut past the road's own end — the junction edge has to stay on a piece of spline that exists.
		var available = _Arm.Forward
			? _Arm.Road.Spline.Length - _Arm.SplineDistance
			: _Arm.SplineDistance;

		_Arm.CutDistance = _Arm.CutDistance.Clamp(0.0f, MathF.Max(0.0f, available));
		_Arm.CutFrame = _Arm.Road.GetWorldFrameAtDistance(_Arm.WorldFrames, _Arm.CutSplineDistance);
		_Arm.Right = _Arm.Forward ? _Arm.CutFrame.Rotation.Right : -_Arm.CutFrame.Rotation.Right;
	}



	/// <summary>
	/// The rounded corner between two neighbouring arms. <paramref name="_Left"/>'s left-hand edge and
	/// <paramref name="_Right"/>'s right-hand edge bound the block between them; the fillet is the circle of radius
	/// <paramref name="_Radius"/> tangent to both. Returns false when the two edges are parallel — two arms pointing
	/// straight away from each other have no corner to round, they just need a strip between them.
	/// </summary>
	public static bool TrySolveCorner(RoadJunctionArm _Left, RoadJunctionArm _Right, float _Radius, out RoadJunctionCorner _Corner)
	{
		_Corner = default;

		var leftNormal = PerpendicularLeft(_Left.Direction);
		var rightNormal = -PerpendicularLeft(_Right.Direction);

		var sweep = WrapAngle(MathF.PI - SignedAngle(_Left.Direction, _Right.Direction));

		if (sweep <= MinimumSweepDegrees.DegreeToRadian() || sweep >= MaximumSweepDegrees.DegreeToRadian())
			return false;

		// The wedge the fillet sits in is what is left of a half turn once the arms' own spread is taken out.
		var interior = MathF.PI - sweep;
		var halfInterior = interior * 0.5f;

		var leftLine = _Left.Origin + leftNormal * _Left.TotalHalfWidth;
		var rightLine = _Right.Origin + rightNormal * _Right.TotalHalfWidth;

		if (!TryIntersectLines(leftLine, _Left.Direction, rightLine, _Right.Direction, out var meeting))
			return false;

		var center = meeting + (leftNormal + rightNormal).Normal * (_Radius / MathF.Sin(halfInterior));

		_Corner = new RoadJunctionCorner
		{
			Center = center,
			Radius = _Radius,
			Sweep = sweep,
			LeftNormal = leftNormal,
			RightNormal = rightNormal,
			LeftCut = Vector3.Dot(center - leftNormal * _Radius - _Left.Origin, _Left.Direction),
			RightCut = Vector3.Dot(center - rightNormal * _Radius - _Right.Origin, _Right.Direction)
		};

		return true;
	}



	private static string BuildKey(RoadJunction _Junction)
	{
		var ids = _Junction.Arms
			.Select(arm => arm.Road.GameObject.Id.ToString())
			.Distinct()
			.OrderBy(id => id);

		return string.Join("|", ids);
	}



	private static bool TryFindClosestPoint(RoadSampling _Road, Vector3 _Point, out Vector3 _Closest, out float _Distance)
	{
		_Closest = Vector3.Zero;
		_Distance = 0.0f;

		var bestDistanceSquared = float.MaxValue;
		var found = false;

		for (var i = 0; i < _Road.Frames.Length - 1; i++)
		{
			var a = _Road.Frames[i].Position;
			var b = _Road.Frames[i + 1].Position;

			var segment = b - a;
			var lengthSquared = segment.LengthSquared;

			var t = lengthSquared <= 0.0001f ? 0.0f : (Vector3.Dot(_Point - a, segment) / lengthSquared).Clamp(0.0f, 1.0f);
			var candidate = a + segment * t;

			var distanceSquared = Distance2D(candidate, _Point);
			distanceSquared *= distanceSquared;

			if (distanceSquared >= bestDistanceSquared)
				continue;

			bestDistanceSquared = distanceSquared;
			_Closest = candidate;
			_Distance = (i + t) * _Road.Spacing;
			found = true;
		}

		return found;
	}



	private static Vector3 GetOutwardDirection(RoadSampling _Road, float _EndDistance)
	{
		var atStart = _EndDistance <= 0.0f;

		var a = atStart ? _Road.Frames[1].Position : _Road.Frames[^2].Position;
		var b = atStart ? _Road.Frames[0].Position : _Road.Frames[^1].Position;

		return Flatten(b - a);
	}



	private static bool TryIntersectSegments(Vector3 _A0, Vector3 _A1, Vector3 _B0, Vector3 _B1, out float _TA, out float _TB)
	{
		_TA = 0.0f;
		_TB = 0.0f;

		var ax = _A1.x - _A0.x;
		var ay = _A1.y - _A0.y;
		var bx = _B1.x - _B0.x;
		var by = _B1.y - _B0.y;

		var denominator = ax * by - ay * bx;

		if (MathF.Abs(denominator) < 0.000001f)
			return false;

		var qx = _B0.x - _A0.x;
		var qy = _B0.y - _A0.y;

		_TA = (qx * by - qy * bx) / denominator;
		_TB = (qx * ay - qy * ax) / denominator;

		return _TA >= 0.0f && _TA <= 1.0f && _TB >= 0.0f && _TB <= 1.0f;
	}



	private static bool TryIntersectLines(Vector3 _PointA, Vector3 _DirectionA, Vector3 _PointB, Vector3 _DirectionB, out Vector3 _Intersection)
	{
		_Intersection = Vector3.Zero;

		var denominator = _DirectionA.x * _DirectionB.y - _DirectionA.y * _DirectionB.x;

		if (MathF.Abs(denominator) < 0.000001f)
			return false;

		var qx = _PointB.x - _PointA.x;
		var qy = _PointB.y - _PointA.y;

		var t = (qx * _DirectionB.y - qy * _DirectionB.x) / denominator;

		_Intersection = _PointA + _DirectionA * t;

		return true;
	}



	private static float SignedAngle(Vector3 _From, Vector3 _To)
	{
		return MathF.Atan2(_From.x * _To.y - _From.y * _To.x, Vector3.Dot(_From, _To));
	}



	private static float WrapAngle(float _Radians)
	{
		while (_Radians < 0.0f)
			_Radians += MathF.PI * 2.0f;

		while (_Radians >= MathF.PI * 2.0f)
			_Radians -= MathF.PI * 2.0f;

		return _Radians;
	}



	private static Vector3 PerpendicularLeft(Vector3 _Direction)
	{
		return new Vector3(-_Direction.y, _Direction.x, 0.0f);
	}



	private static Vector3 Flatten(Vector3 _Direction)
	{
		var flat = new Vector3(_Direction.x, _Direction.y, 0.0f);

		return flat.IsNearZeroLength ? Vector3.Forward : flat.Normal;
	}



	private static float Distance2D(Vector3 _A, Vector3 _B)
	{
		return new Vector2(_A.x - _B.x, _A.y - _B.y).Length;
	}
}

/// <summary>The rounded block corner between two neighbouring arms, in world space.</summary>
public readonly struct RoadJunctionCorner
{
	public Vector3 Center { get; init; }
	public float Radius { get; init; }

	/// <summary>How far the fillet arc turns, from the left arm's edge round to the right arm's.</summary>
	public float Sweep { get; init; }

	public Vector3 LeftNormal { get; init; }
	public Vector3 RightNormal { get; init; }

	public float LeftCut { get; init; }
	public float RightCut { get; init; }
}
