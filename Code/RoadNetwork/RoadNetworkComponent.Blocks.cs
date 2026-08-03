using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace RedSnail.RoadTool;

public sealed partial class RoadNetworkComponent
{
	private const string BlockTag = "road_block";

	/// <summary>
	/// Fills the ground enclosed by the roads. Each block ramps up from the kerbs around it to one flat middle, so the
	/// space behind a pavement is ground rather than void without anyone mapping it by hand.
	/// Off by default: a scene that filled its blocks with extensions would otherwise grow a second surface through them
	/// the moment it was opened. Clear those first — there is a button for it below.
	/// </summary>
	[Property, FeatureEnabled("Blocks", Icon = "crop_square", Tint = EditorTint.Yellow)]
	public bool HasBlocks { get; set { field = value; m_IsDirty = true; } } = false;

	[Property(Title = "Material"), Feature("Blocks")]
	public Material BlockMaterial { get; set { field = value; m_IsDirty = true; } }

	[Property(Title = "Texture Repeat"), Feature("Blocks")]
	public float BlockTextureRepeat { get; set { field = value.Clamp(1.0f, 100000.0f); m_IsDirty = true; } } = 500.0f;

	[Property(Title = "Height Mode"), Feature("Blocks"), Group("Shape")]
	public RoadBlockHeightMode BlockHeightMode { get; set { field = value; m_IsDirty = true; } } = RoadBlockHeightMode.PlaneFit;

	/// <summary>
	/// How far in from the kerbs the ground takes to reach its flat middle where there is no height to make up. Wherever
	/// there is, the ramp widens on its own until it is under <see cref="BlockMaxSlope"/> — this is the floor, not the
	/// width.
	/// </summary>
	[Property(Title = "Min Ramp Width"), Feature("Blocks"), Group("Shape"), Range(10.0f, 2000.0f)]
	public float BlockRampWidth { get; set { field = value; m_IsDirty = true; } } = 300.0f;

	/// <summary>How finely the ramp is stepped. More steps ease the crest and the toe; one gives a hard-edged wedge.</summary>
	[Property(Title = "Ramp Steps"), Feature("Blocks"), Group("Shape"), Range(1, 12)]
	public int BlockRampSegments { get; set { field = value; m_IsDirty = true; } } = 4;

	/// <summary>
	/// Steepest the ground inside a block is allowed to get, as a rise over run. It sets how far a ramp reaches in to
	/// make up the drop to a road, and it is also the tilt at which the flat middle is levelled off instead of following
	/// the roads around it. Lower is gentler and eats more of the block.
	/// </summary>
	[Property(Title = "Max Slope"), Feature("Blocks"), Group("Shape"), Range(0.02f, 1.0f)]
	public float BlockMaxSlope { get; set { field = value; m_IsDirty = true; } } = 0.25f;

	/// <summary>
	/// Blocks wider than this across are left alone. A road network that has not closed up yet can enclose most of the
	/// map in one face, and meshing that would spend the editor's afternoon on ground nobody asked for. 0 lifts the cap.
	/// </summary>
	[Property(Title = "Max Block Size"), Feature("Blocks"), Group("Limits")]
	public float MaxBlockSize { get; set { field = value.Clamp(0.0f, 1000000.0f); m_IsDirty = true; } } = 12000.0f;

	private readonly List<RoadBlock> m_Blocks = [];

	/// <summary>
	/// Outlines of blocks whose ground could not be built, by key. Kept so <see cref="DrawBlockGizmos"/> can point at
	/// them — a solve runs on every frame of a road drag, so warning about these in the log would bury everything else.
	/// </summary>
	private readonly Dictionary<string, List<Vector3>> m_FailedBlocks = [];



	private void BuildBlocks()
	{
		m_Blocks.Clear();
		m_Hulls.Clear();

		var maxArea = MaxBlockSize > 0.0f ? MaxBlockSize * MaxBlockSize : 0.0f;
		var faces = RoadBlockSolver.Solve(Scene, m_Junctions, maxArea);

		// The hulls come out of the same walk but belong to the coast, which is a feature of its own — so they are kept
		// whether or not anyone wanted the blocks filled.
		m_Hulls.AddRange(faces.Hulls);

		if (!HasBlocks)
		{
			ClearBlocks();
			return;
		}

		m_Blocks.AddRange(faces.Blocks);

		var keys = m_Blocks.Select(block => block.Key).ToHashSet();

		foreach (var stale in m_FailedBlocks.Keys.Where(key => !keys.Contains(key)).ToList())
			m_FailedBlocks.Remove(stale);

		var objects = MatchBlockObjects();

		foreach (var block in m_Blocks)
			BuildBlockObject(block, objects);
	}



	private void BuildBlockObject(RoadBlock _Block, Dictionary<RoadBlock, RoadBlockComponent> _Objects)
	{
		var component = _Objects.TryGetValue(_Block, out var existing) ? existing : CreateBlockObject();

		// A locked block keeps whatever is under it, which means its object must not be moved either — the mesh is built
		// in its space, so nudging the object would drag a hand-edited surface off the roads it was fitted to.
		if (component.IsLocked)
			return;

		var mode = component.HeightModeOverride == RoadBlockHeightMode.Inherit ? BlockHeightMode : component.HeightModeOverride;
		var rampWidth = component.RampWidthOverride > 0.0f ? component.RampWidthOverride : BlockRampWidth;
		var material = component.MaterialOverride ?? BlockMaterial ?? Material.Load("materials/dev/reflectivity_50.vmat");

		var plane = _Block.SolvePlane(mode, component.ManualHeight, BlockMaxSlope);
		var signature = BuildBlockSignature(_Block, plane, rampWidth, component.FillGround);

		if (!component.NeedsRebuild(signature, material))
			return;

		component.BlockKey = _Block.Key;
		component.GameObject.Name = $"Block ({_Block.Roads.Count} roads)";
		component.GameObject.WorldPosition = _Block.Center;
		component.GameObject.WorldRotation = Rotation.Identity;

		BuildBlockMesh(_Block, plane, rampWidth, material, component);

		component.MarkBuilt(signature, material);
	}



	/// <summary>Everything the block's ground is built from, so an unchanged block can be left alone.</summary>
	private float[] BuildBlockSignature(RoadBlock _Block, RoadBlockPlane _Plane, float _RampWidth, bool _FillGround)
	{
		var signature = new float[8 + _Block.Boundary.Count * 3];
		var index = 0;

		signature[index++] = _Plane.Gradient.x;
		signature[index++] = _Plane.Gradient.y;
		signature[index++] = _Plane.Offset;
		signature[index++] = _RampWidth;
		signature[index++] = BlockMaxSlope;
		signature[index++] = BlockRampSegments;
		signature[index++] = BlockTextureRepeat;
		signature[index++] = _FillGround ? 1.0f : 0.0f;

		foreach (var point in _Block.Boundary)
		{
			signature[index++] = point.x;
			signature[index++] = point.y;
			signature[index++] = point.z;
		}

		return signature;
	}



	private void BuildBlockMesh(RoadBlock _Block, RoadBlockPlane _Plane, float _RampWidth, Material _Material, RoadBlockComponent _Component)
	{
		foreach (var child in _Component.GameObject.Children.ToList())
			child.Destroy();

		m_FailedBlocks.Remove(_Block.Key);

		if (!_Component.FillGround)
			return;

		var mesh = RoadBlockMesh.Build(_Block, _Plane, _Component.GameObject.WorldTransform, _Material, BlockTextureRepeat, _RampWidth, BlockMaxSlope, BlockRampSegments);

		if (mesh is null)
		{
			m_FailedBlocks[_Block.Key] = _Block.Boundary;
			return;
		}

		var ground = new GameObject(_Component.GameObject, true, "Ground");

		var meshComponent = ground.AddComponent<MeshComponent>();
		meshComponent.Mesh = mesh;
		meshComponent.SmoothingAngle = 40.0f;
	}



	/// <summary>
	/// Pairs each solved block with the object that represented it last time, and destroys the objects nothing matched —
	/// those are blocks a road has been dragged out of.
	/// </summary>
	private Dictionary<RoadBlock, RoadBlockComponent> MatchBlockObjects()
	{
		var existing = GameObject.Children
			.Where(child => child.Tags.Has(BlockTag))
			.Select(child => child.Components.Get<RoadBlockComponent>())
			.Where(component => component.IsValid())
			.ToList();

		var matched = new Dictionary<RoadBlock, RoadBlockComponent>();

		foreach (var block in m_Blocks)
		{
			var match = existing.FirstOrDefault(component => component.BlockKey == block.Key && !matched.ContainsValue(component));

			if (match.IsValid())
				matched[block] = match;
		}

		foreach (var component in existing)
		{
			// A locked block is the one thing a re-solve must not take away: it is there because someone built on it.
			if (!matched.ContainsValue(component) && !component.IsLocked)
				component.GameObject.Destroy();
		}

		return matched;
	}



	private RoadBlockComponent CreateBlockObject()
	{
		var go = new GameObject(GameObject, true, "Block");
		go.Tags.Add(BlockTag);

		return go.AddComponent<RoadBlockComponent>();
	}



	private void ClearBlocks()
	{
		m_Blocks.Clear();
		m_FailedBlocks.Clear();

		foreach (var child in GameObject.Children.Where(child => child.Tags.Has(BlockTag)).ToList())
			child.Destroy();
	}



	private void DrawBlockGizmos()
	{
		Gizmo.Draw.Color = Color.Green;

		foreach (var block in m_Blocks)
		{
			for (var i = 0; i < block.Boundary.Count; i++)
				Gizmo.Draw.Line(block.Boundary[i], block.Boundary[(i + 1) % block.Boundary.Count]);
		}

		Gizmo.Draw.Color = Color.Red;

		foreach (var outline in m_FailedBlocks.Values)
		{
			for (var i = 0; i < outline.Count; i++)
				Gizmo.Draw.Line(outline[i], outline[(i + 1) % outline.Count]);
		}
	}



	/// <summary>
	/// Removes the flat extension strips roads used to fill their blocks with before the network did it. Matched on the
	/// names the extension baker gives them, because that is all a scene saved before this existed has to go on.
	/// Walls and other extensions are left alone — those are still the right tool for what runs alongside a single road.
	/// </summary>
	[Button("Clear Legacy Block Extensions"), Feature("Blocks"), Group("Limits")]
	private void ClearLegacyBlockExtensions()
	{
		if (!Scene.IsValid() || !Scene.IsEditor)
			return;

		var removed = 0;

		foreach (var road in Scene.GetAll<RoadComponent>())
		{
			if (road.IsValid())
				removed += road.ClearFlatExtensions();
		}

		Log.Info($"RoadTool: removed {removed} legacy block extension meshes.");
	}
}
