using System;
using System.Linq;
using System.Collections.Generic;
using Sandbox;

namespace RedSnail.RoadTool;

public partial class RoadComponent
{
	private bool m_DoesLamppostsNeedRebuild = false;

	[Property, FeatureEnabled("Lampposts", Icon = "light_mode", Tint = EditorTint.Red), Change] private bool HasLampposts { get; set; } = false;
	[Property, Feature("Lampposts")] public GameObject LamppostPrefab { get; set { field = value; m_DoesLamppostsNeedRebuild = true; } }
	[Property, Feature("Lampposts"), Range(50.0f, 2000.0f)] private float LamppostSpacing { get; set { field = value.Clamp(10.0f, 100000.0f); m_DoesLamppostsNeedRebuild = true; } } = 50.0f;
	[Property, Feature("Lampposts"), Range(-200.0f, 200.0f)] private float LamppostOffsetFromSidewalk { get; set { field = value; m_DoesLamppostsNeedRebuild = true; } } = 10.0f;
	[Property, Feature("Lampposts"), Range(0.0f, 10.0f)] private float LamppostHeightOffset { get; set { field = value; m_DoesLamppostsNeedRebuild = true; } } = 0.0f;
	[Property, Feature("Lampposts")] private LamppostSide LamppostPlacement { get; set { field = value; m_DoesLamppostsNeedRebuild = true; } } = LamppostSide.Both;
	[Property, Feature("Lampposts")] private bool AlignToSplineRotation { get; set { field = value; m_DoesLamppostsNeedRebuild = true; } } = true;
	[Property(Title = "Keep Vertical (World Up)"), Feature("Lampposts")] private bool KeepVertical { get; set { field = value; m_DoesLamppostsNeedRebuild = true; } } = true;
	[Property, Feature("Lampposts"), Range(0.0f, 360.0f)] private float LamppostRotationOffset { get; set { field = value; m_DoesLamppostsNeedRebuild = true; } } = 0.0f;
	[Property, Feature("Lampposts"), Range(0.0f, 100.0f)] private float StartOffset { get; set { field = value; m_DoesLamppostsNeedRebuild = true; } } = 0.0f;
	[Property, Feature("Lampposts"), Range(0.0f, 100.0f)] private float EndOffset { get; set { field = value; m_DoesLamppostsNeedRebuild = true; } } = 0.0f;

	public enum LamppostSide
	{
		Left,
		Right,
		Both,
		Alternating
	}



	private void OnHasLamppostsChanged(bool _OldValue, bool _NewValue)
	{
		m_DoesLamppostsNeedRebuild = true;
	}



	private void CreateLampposts()
	{
		RemoveLampposts();

		if (!HasLampposts || !LamppostPrefab.IsValid())
			return;

		BuildLampposts();
	}



	private void RemoveLampposts()
	{
		if (SandboxUtility.IsInPlayMode)
			return;

		var containerObject = GameObject.Children.FirstOrDefault(x => x.Name == "Lampposts");

		if (containerObject.IsValid())
		{
			containerObject.Destroy();
		}
	}



	private void UpdateLampposts()
	{
		if (m_DoesLamppostsNeedRebuild)
		{
			CreateLampposts();

			m_DoesLamppostsNeedRebuild = false;
		}
	}



	private void BuildLampposts()
	{
		if (SandboxUtility.IsInPlayMode)
			return;

		var splineLength = Spline.Length;
		var from = StartOffset;
		var to = splineLength - EndOffset;

		if (to - from <= 0.0f)
			return;

		GetSplineFrameData(out var frames, out var segmentsToKeep);

		var simplifiedPositions = new List<(Transform Frame, float Distance)>();

		foreach (var index in segmentsToKeep)
		{
			var t = (float)index / (frames.Length - 1);

			simplifiedPositions.Add((frames[index], t * splineLength));
		}

		var containerObject = new GameObject(GameObject, true, "Lampposts");
		containerObject.Tags.Add("road_props");

		var placed = 0;

		foreach (var stretch in GetOpenStretches(from, to))
			placed = AddLamppostStretch(containerObject, simplifiedPositions, stretch.From, stretch.To, placed);
	}



	/// <summary>
	/// Spaces lampposts over one uninterrupted stretch of road. Both ends always get one and the count in between is
	/// rounded to whatever keeps the spacing closest to <see cref="LamppostSpacing"/> — at a junction that end is the
	/// corner of its sidewalk, which is where a lamppost belongs anyway.
	/// <paramref name="_Placed"/> carries the running count across stretches so an alternating layout keeps its rhythm
	/// through an intersection instead of restarting on the same side after it.
	/// </summary>
	private int AddLamppostStretch(GameObject _Container, List<(Transform Frame, float Distance)> _Positions, float _From, float _To, int _Placed)
	{
		var length = _To - _From;

		if (length <= 0.0f)
			return _Placed;

		var count = (int)MathF.Round(length / LamppostSpacing);

		var lateralOffset = RoadWidth * 0.5f + (HasSidewalk ? SidewalkWidth : 0.0f) + LamppostOffsetFromSidewalk;
		var verticalOffset = LamppostHeightOffset + (HasSidewalk ? SidewalkHeight : 0.0f);

		for (var i = 0; i <= count; i++)
		{
			// A stretch shorter than half the spacing — two junctions almost on top of each other — gets a single
			// lamppost in the middle instead of one at each end, which would leave two of them nearly touching.
			var distance = count == 0 ? _From + length * 0.5f : _From + length * i / count;

			var frame = InterpolateFrameAtDistance(_Positions, distance);

			var basePosition = frame.Position;
			var forward = frame.Rotation.Forward;
			var up = frame.Rotation.Up;
			var right = frame.Rotation.Right;

			var placeLeft = LamppostPlacement is LamppostSide.Left or LamppostSide.Both || (LamppostPlacement == LamppostSide.Alternating && _Placed % 2 == 0);
			var placeRight = LamppostPlacement is LamppostSide.Right or LamppostSide.Both || (LamppostPlacement == LamppostSide.Alternating && _Placed % 2 != 0);

			if (placeLeft)
			{
				var position = basePosition - right * lateralOffset + up * verticalOffset;

				CreateLamppost(_Container, position, CalculateLamppostRotation(forward, up, LamppostRotationOffset));
			}

			if (placeRight)
			{
				var position = basePosition + right * lateralOffset + up * verticalOffset;

				CreateLamppost(_Container, position, CalculateLamppostRotation(forward, up, LamppostRotationOffset + 180.0f));
			}

			_Placed++;
		}

		return _Placed;
	}



	private void CreateLamppost(GameObject _Parent, Vector3 _Position, Rotation _Rotation)
	{
		if (!LamppostPrefab.IsValid())
			return;

		var lamppostObject = LamppostPrefab.Clone(_Parent, _Position, _Rotation, Vector3.One);

		if (!lamppostObject.IsValid())
			return;

		lamppostObject.LocalPosition = _Position;
		lamppostObject.LocalRotation = _Rotation;
	}



	private Rotation CalculateLamppostRotation(Vector3 _Forward, Vector3 _SplineUp, float _YawOffset)
	{
		if (!AlignToSplineRotation)
			return Rotation.FromYaw(_YawOffset);

		Rotation finalRotation;

		if (KeepVertical)
		{
			var flatForward = _Forward.WithZ(0).Normal;

			if (flatForward.Length > 0.001f)
			{
				finalRotation = Rotation.LookAt(flatForward, Vector3.Up);
			}
			else
			{
				finalRotation = Rotation.FromYaw(_YawOffset);
			}
		}
		else
		{
			finalRotation = Rotation.LookAt(_Forward, _SplineUp);
		}

		return finalRotation * Rotation.FromYaw(_YawOffset);
	}
}
