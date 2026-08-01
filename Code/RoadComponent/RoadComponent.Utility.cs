using System;
using System.Collections.Generic;
using System.Numerics;
using System.Linq;
using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>One uninterrupted stretch of a road's centerline, together with the piece of the spline it covers.</summary>
public readonly struct RoadFrameRun
{
	public Transform[] Frames { get; init; }

	/// <summary>Distance along the spline the run starts at — a junction's cut, or 0 at the spline's own start.</summary>
	public float From { get; init; }

	/// <summary>Distance along the spline the run ends at — a junction's cut, or the spline's length at its end.</summary>
	public float To { get; init; }
}

public partial class RoadComponent
{
	private static Vector3 ParallelTransport(Vector3 _Up, Vector3 _PreviousTangent, Vector3 _CurrentTangent)
	{
		var rotationAxis = Vector3.Cross(_PreviousTangent, _CurrentTangent);
		var dotProduct = Vector3.Dot(_PreviousTangent, _CurrentTangent);
		var angle = MathF.Acos(dotProduct.Clamp(-1.0f, 1.0f));

		if (rotationAxis.LengthSquared > 0.0001f && angle > 0.0001f)
		{
			rotationAxis = rotationAxis.Normal;

			_Up = RotateVectorAroundAxis(_Up, rotationAxis, angle);
		}

		return _Up;
	}



	private static Vector3 RotateVectorAroundAxis(Vector3 _Vector, Vector3 _Axis, float _Angle)
	{
		var rotation = Quaternion.CreateFromAxisAngle(_Axis, _Angle);

		return System.Numerics.Vector3.Transform(_Vector, rotation);
	}



	private static Transform[] CalculateTangentFramesUsingUpDir(Spline _Spline, int _FrameCount)
	{
		var frames = new Transform[_FrameCount];

		var totalSplineLength = _Spline.Length;

		var sample = _Spline.SampleAtDistance(0.0f);
		sample.Up = Vector3.Up;

		// Choose an initial up vector if tangent is parallel to Up
		if (MathF.Abs(Vector3.Dot(sample.Tangent, sample.Up)) > 0.999f)
		{
			sample.Up = Vector3.Right;
		}

		for (var i = 0; i < _FrameCount; i++)
		{
			var t = 0.0f;

			if (_FrameCount > 1)
				t = (float)i / (_FrameCount - 1);

			var distance = t * totalSplineLength;

			sample = _Spline.SampleAtDistance(distance);

			// Apply roll
			var newUp = Rotation.FromAxis(sample.Tangent, sample.Roll) * sample.Up;

			var rotation = Rotation.LookAt(sample.Tangent, newUp);

			frames[i] = new Transform(sample.Position, rotation, sample.Scale);
		}

		return frames;
	}



	private static Transform[] CalculateRotationMinimizingTangentFrames(Spline _Spline, int _FrameCount)
	{
		var frames = new Transform[_FrameCount];

		var totalSplineLength = _Spline.Length;

		// Initialize the up vector
		var previousSample = _Spline.SampleAtDistance(0.0f);
		var up = Vector3.Up;

		// Choose an initial up vector if tangent is parallel to Up
		if (MathF.Abs(Vector3.Dot(previousSample.Tangent, up)) > 0.999f)
		{
			up = Vector3.Right;
		}

		up = Rotation.FromAxis(previousSample.Tangent, previousSample.Roll) * up;

		frames[0] = new Transform(previousSample.Position, Rotation.LookAt(previousSample.Tangent, up), previousSample.Scale);

		for (var i = 1; i < _FrameCount; i++)
		{
			var t = 0.0f;

			if (_FrameCount > 1)
				t = (float)i / (_FrameCount - 1);

			var distance = t * totalSplineLength;

			var sample = _Spline.SampleAtDistance(distance);

			// Parallel transport the up vector
			up = GetRotationMinimizingNormal(previousSample.Position, previousSample.Tangent, up, sample.Position, sample.Tangent);

			// Apply roll
			var deltaRoll = sample.Roll - previousSample.Roll;
			up = Rotation.FromAxis(sample.Tangent, deltaRoll) * up;

			var rotation = Rotation.LookAt(sample.Tangent, up);

			frames[i] = new Transform(sample.Position, rotation, sample.Scale);

			previousSample = sample;
		}

		// Correct up vectors for looped splines
		if (_Spline.IsLoop && frames.Length > 1)
		{
			var startUp = frames[0].Rotation.Up;
			var endUp = frames[^1].Rotation.Up;

			var theta = MathF.Acos(Vector3.Dot(startUp, endUp)) / (frames.Length - 1);
			if (Vector3.Dot(frames[0].Rotation.Forward, Vector3.Cross(startUp, endUp)) > 0)
			{
				theta = -theta;
			}

			for (var i = 0; i < frames.Length; i++)
			{
				var R = Rotation.FromAxis(frames[i].Rotation.Forward, (theta * i).RadianToDegree());
				var correctedUp = R * frames[i].Rotation.Up;
				frames[i] = new Transform(frames[i].Position, Rotation.LookAt(frames[i].Rotation.Forward, correctedUp), frames[i].Scale);
			}
		}

		return frames;
	}



	private static Vector3 GetRotationMinimizingNormal(Vector3 _PosA, Vector3 _TangentA, Vector3 _NormalA, Vector3 _PosB, Vector3 _TangentB)
	{
		// Source: https://www.microsoft.com/en-us/research/wp-content/uploads/2016/12/Computation-of-rotation-minimizing-frames.pdf
		var v1 = _PosB - _PosA;

		var v1DotV1Half = Vector3.Dot(v1, v1) / 2.0f;
		var r1 = Vector3.Dot(v1, _NormalA) / v1DotV1Half;
		var r2 = Vector3.Dot(v1, _TangentA) / v1DotV1Half;

		var nL = _NormalA - r1 * v1;
		var tL = _TangentA - r2 * v1;
		var v2 = _TangentB - tL;

		var r3 = Vector3.Dot(v2, nL) / Vector3.Dot(v2, v2);

		return (nL - 2f * r3 * v2).Normal;
	}



	private static List<int> DetectImportantSegments(Transform[] _Frames, int _SegmentCount, int _MinSegmentsToMerge, float _StraightThreshold)
	{
		List<int> important =
		[
			0 // Always keep first
		];

		var straightRun = new List<int>();

		for (var i = 1; i < _SegmentCount; i++)
		{
			var angle = CalculateAngleBetweenSegments(_Frames[i - 1], _Frames[i], _Frames[i + 1]);

			// This segment is straight
			if (angle < _StraightThreshold)
			{
				straightRun.Add(i);
			}

			// This segment has curvature
			else
			{
				if (straightRun.Count < _MinSegmentsToMerge)
				{
					important.AddRange(straightRun);
				}

				straightRun.Clear();

				// Keep this curved point
				important.Add(i);
			}
		}

		// Handle remaining straight run at the end
		if (straightRun.Count > 0 && straightRun.Count < _MinSegmentsToMerge)
		{
			important.AddRange(straightRun);
		}

		// Always keep last
		important.Add(_SegmentCount);

		// Remove duplicates and sort
		important = important.Distinct().OrderBy(x => x).ToList();

		return important;
	}



	private static float CalculateAngleBetweenSegments(Transform _Previous, Transform _Current, Transform _Next)
	{
		var dir1 = (_Current.Position - _Previous.Position).Normal;
		var dir2 = (_Next.Position - _Current.Position).Normal;

		if (dir1.IsNearZeroLength || dir2.IsNearZeroLength)
			return 0.0f;

		var dot = Vector3.Dot(dir1, dir2).Clamp(-1.0f, 1.0f);
		var angleRadians = float.Acos(dot);

		return angleRadians.RadianToDegree();
	}



	private static Transform InterpolateFrameAtDistance(List<(Transform frame, float distance)> _SimplifiedPositions, float _TargetDistance)
	{
		// Find the segment containing the target distance
		for (var i = 0; i < _SimplifiedPositions.Count - 1; i++)
		{
			var d0 = _SimplifiedPositions[i].distance;
			var d1 = _SimplifiedPositions[i + 1].distance;

			if (_TargetDistance >= d0 && _TargetDistance <= d1)
			{
				// Interpolate between these two frames
				var segmentLength = d1 - d0;
				var t = segmentLength > 0 ? (_TargetDistance - d0) / segmentLength : 0;

				var f0 = _SimplifiedPositions[i].frame;
				var f1 = _SimplifiedPositions[i + 1].frame;

				var position = Vector3.Lerp(f0.Position, f1.Position, t);
				var rotation = Rotation.Slerp(f0.Rotation, f1.Rotation, t);

				return new Transform(position, rotation);
			}
		}

		// If not found, return the closest frame
		if (_TargetDistance <= _SimplifiedPositions[0].distance)
			return _SimplifiedPositions[0].frame;

		return _SimplifiedPositions[^1].frame;
	}



	private void GetSplineFrameData(out Transform[] _Frames, out List<int> _SegmentsToKeep, float? _PrecisionOverride = null)
	{
		var precision = _PrecisionOverride ?? RoadPrecision;
		var segmentCount = Math.Max(2, (int)Math.Ceiling(Spline.Length / precision));
		var frameCount = segmentCount + 1;

		_Frames = UseRotationMinimizingFrames
			? CalculateRotationMinimizingTangentFrames(Spline, frameCount)
			: CalculateTangentFramesUsingUpDir(Spline, frameCount);

		_SegmentsToKeep = new List<int>();

		if (AutoSimplify)
		{
			_SegmentsToKeep = DetectImportantSegments(_Frames, segmentCount, MinSegmentsToMerge, StraightThreshold);
			return;
		}

		for (var i = 0; i <= segmentCount; i++)
			_SegmentsToKeep.Add(i);
	}



	/// <summary>
	/// The centerline frames to build from, split into the contiguous runs that survive <see cref="JunctionGaps"/>.
	/// Anything that forms a continuous surface along the road — road, sidewalk, lines — has to build one strip per run,
	/// otherwise it would run straight through an intersection instead of stopping at its edge.
	/// </summary>
	private List<Transform[]> GetSplineFrameRuns(float? _PrecisionOverride = null)
	{
		return GetSplineFrameRunsWithRange(_PrecisionOverride).Select(run => run.Frames).ToList();
	}



	/// <summary>
	/// <see cref="GetSplineFrameRuns"/> with each run's stretch of the spline attached. The block solver needs the range
	/// to tell which junction sits at either end of a run — that is what turns a pile of road strips into a graph it can
	/// walk. The frames at a gap boundary are sampled exactly, so a run ends where the junction mesh begins.
	/// </summary>
	private List<RoadFrameRun> GetSplineFrameRunsWithRange(float? _PrecisionOverride = null)
	{
		GetSplineFrameData(out var frames, out var segmentsToKeep, _PrecisionOverride);

		var length = Spline.Length;
		var lastFrame = frames.Length - 1;

		if (JunctionGaps.Count == 0 || lastFrame <= 0 || length <= 0.0f)
			return [new RoadFrameRun { Frames = segmentsToKeep.Select(index => frames[index]).ToArray(), From = 0.0f, To = length }];

		var spacing = length / lastFrame;

		var runs = new List<RoadFrameRun>();
		var current = new List<Transform>();
		var runStart = 0.0f;

		foreach (var index in segmentsToKeep)
		{
			var distance = index * spacing;
			var gap = FindJunctionGapAt(distance);

			if (gap is null)
			{
				// Entering a stretch of open road: start it exactly at the junction edge we just left.
				if (current.Count == 0)
				{
					var previousGap = FindJunctionGapEndingBefore(distance);

					runStart = previousGap?.To ?? distance;

					if (previousGap.HasValue)
						current.Add(SampleFrameAtDistance(frames, spacing, previousGap.Value.To));
				}

				current.Add(frames[index]);
				continue;
			}

			// Inside a gap: close the run off at the junction edge and drop everything until the road resumes.
			if (current.Count > 0)
			{
				current.Add(SampleFrameAtDistance(frames, spacing, gap.Value.From));
				runs.Add(new RoadFrameRun { Frames = current.ToArray(), From = runStart, To = gap.Value.From });
				current = [];
			}
		}

		if (current.Count > 0)
			runs.Add(new RoadFrameRun { Frames = current.ToArray(), From = runStart, To = length });

		return runs.Where(run => run.Frames.Length >= 2).ToList();
	}



	/// <summary>
	/// A frame at an arbitrary distance, interpolated between the two neighbouring frames rather than resampled from
	/// the spline. The built surface is straight between frames, so interpolating is what keeps a run's end flush with
	/// the junction mesh — resampling the true curve would leave a sliver of a gap on the outside of a bend.
	/// </summary>
	private static Transform SampleFrameAtDistance(Transform[] _Frames, float _Spacing, float _Distance)
	{
		var exact = (_Distance / _Spacing).Clamp(0.0f, _Frames.Length - 1);
		var lower = (int)MathF.Floor(exact);
		var upper = Math.Min(lower + 1, _Frames.Length - 1);
		var t = exact - lower;

		var a = _Frames[lower];
		var b = _Frames[upper];

		return new Transform(Vector3.Lerp(a.Position, b.Position, t), Rotation.Slerp(a.Rotation, b.Rotation, t), a.Scale);
	}
}
