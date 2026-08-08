using Sandbox;

namespace RedSnail.RoadTool;

/// <summary>
/// Sits on a generated block and is the only part of it worth editing by hand. The ground underneath is thrown away and
/// rebuilt whenever a road moves, so the object survives a rebuild purely to carry the settings below across it —
/// matched back up by <see cref="BlockKey"/>. Adding it yourself does nothing; the network owns these.
/// </summary>
[Icon("crop_square")]
public sealed class RoadBlockComponent : Component, Component.ExecuteInEditor
{
	/// <summary>The roads that enclose this block, so the network can hand this object's overrides back after a re-solve.</summary>
	[Property, ReadOnly, Feature("Block", Icon = "crop_square", Tint = EditorTint.Yellow)]
	public string BlockKey { get; set; }

	/// <summary>
	/// Stops this block being filled at all, for the ones with something built in them by hand — a car park, a plaza with
	/// its own mesh. The block is still solved, so turning this back on restores it.
	/// </summary>
	[Property(Title = "Fill Ground"), Feature("Block")]
	public bool FillGround
	{
		get;
		set
		{
			field = value;

			RoadNetworkComponent.Invalidate(Scene);
		}
	} = true;

	/// <summary>
	/// Keeps the ground from being rebuilt when the network re-solves, so a mesh edited with the mapping tool survives.
	/// The same escape hatch the road's own surfaces have.
	/// </summary>
	[Property(Title = "🔒 Locked"), Feature("Block")]
	public bool IsLocked { get; set; } = false;

	/// <summary>Leave empty to take the network's block material.</summary>
	[Property(Title = "Material"), Feature("Block")]
	public Material MaterialOverride
	{
		get;
		set
		{
			field = value;

			RoadNetworkComponent.Invalidate(Scene);
		}
	}

	[Property(Title = "Height Mode"), Feature("Block")]
	public RoadBlockHeightMode HeightModeOverride
	{
		get;
		set
		{
			field = value;

			RoadNetworkComponent.Invalidate(Scene);
		}
	} = RoadBlockHeightMode.Inherit;

	[Property(Title = "Manual Height"), Feature("Block"), ShowIf(nameof(HeightModeOverride), RoadBlockHeightMode.Manual)]
	public float ManualHeight
	{
		get;
		set
		{
			field = value;

			RoadNetworkComponent.Invalidate(Scene);
		}
	} = 0.0f;

	/// <summary>
	/// How far this block alone ramps in from the kerbs where there is no height to make up; it still widens on its own
	/// wherever there is, and past the point where the ramps meet the block comes out as one dish. 0 falls back to the
	/// network's width.
	/// </summary>
	[Property(Title = "Min Ramp Width"), Feature("Block"), Range(0.0f, 2000.0f)]
	public float RampWidthOverride
	{
		get;
		set
		{
			field = value;

			RoadNetworkComponent.Invalidate(Scene);
		}
	} = 0.0f;

	/// <summary>
	/// The outline and settings the current ground was built from. Dragging a road re-solves the whole network every
	/// frame, but most blocks in a scene come out identical — comparing this is what stops them all being rebuilt anyway.
	/// Deliberately not serialized: a freshly loaded scene has no mesh to trust, so it should rebuild.
	/// </summary>
	private float[] m_MeshSignature;

	/// <summary>Kept beside the signature because a material is the one input to the ground that is not a number.</summary>
	private Material m_MeshMaterial;



	public bool NeedsRebuild(float[] _Signature, Material _Material)
	{
		if (m_MeshSignature is null || m_MeshSignature.Length != _Signature.Length)
			return true;

		if (!ReferenceEquals(m_MeshMaterial, _Material))
			return true;

		for (var i = 0; i < _Signature.Length; i++)
		{
			if (!m_MeshSignature[i].AlmostEqual(_Signature[i]))
				return true;
		}

		return false;
	}



	public void MarkBuilt(float[] _Signature, Material _Material)
	{
		m_MeshSignature = _Signature;
		m_MeshMaterial = _Material;
	}
}
