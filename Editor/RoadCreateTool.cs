using Sandbox;
using Editor;

namespace RedSnail.RoadTool.Editor;

/// <summary>
/// Creates roads. There is no intersection to create — drag two roads across each other and
/// <see cref="RoadNetworkComponent"/> builds the junction where they overlap.
/// </summary>
[Title("Create Road")]
[Icon("route")]
[Alias("road_create")]
[Group("1")]
[Order(0)]
public class RoadCreateTool : EditorTool
{
	public override Widget CreateToolSidebar()
	{
		ToolSidebarWidget sidebar = new ToolSidebarWidget();
		sidebar.AddTitle("Road", "route");

		Layout group = sidebar.AddGroup("Create");
		Layout row = Layout.Row();

		sidebar.CreateButton("Create Road", "route", null, CreateRoad, true, row);
		sidebar.CreateButton("Rebuild Junctions", "hub", null, RebuildJunctions, true, row);

		row.Spacing = 5;
		row.AddStretchCell();

		group.Add(row);

		sidebar.Layout.Add(group);
		sidebar.Layout.AddStretchCell();

		return sidebar;
	}



	private static void CreateRoad()
	{
		var scene = SceneEditorSession.Active.Scene;

		GameObject go = scene.CreateObject();
		go.Name = "Road";
		go.AddComponent<RoadComponent>();

		RoadNetworkComponent.Ensure(scene);
	}



	/// <summary>The network keeps itself up to date; this is the button for when a scene needs a nudge after an import or a hotload.</summary>
	private static void RebuildJunctions()
	{
		var scene = SceneEditorSession.Active.Scene;

		RoadNetworkComponent.Ensure(scene);
		RoadNetworkComponent.Invalidate(scene);
	}
}
