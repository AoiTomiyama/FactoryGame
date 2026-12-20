using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed class PlacementPortPreviewAdapter
{
    private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
    private static readonly Color InputColor = new(.08f, .75f, 1f);
    private static readonly Color OutputColor = new(1f, .49f, .08f);
    private static readonly Color FootprintColor = new(.92f, .92f, .86f);
    internal static readonly Color ObstructionColor = new(1f, .29f, .21f);
    private static readonly Color BlockedFootprintColor = new(.52f, .04f, .04f);
    private readonly List<(MeshFilter Filter, MeshRenderer Renderer)> _markers = new();
    private readonly MaterialPropertyBlock _properties = new();
    private readonly Transform _parent;
    private Mesh _arrow;
    private Mesh _outline;
    private Material _material;
    private int _used;

    public PlacementPortPreviewAdapter(Transform parent) => _parent = parent;

    public void Begin() => _used = 0;

    public void ShowFootprint(GridFieldDatabaseAdapter grid, CellFootprintDomain shape,
        Vector3Int anchor, Quaternion rotation)
    {
        _outline ??= CreateOutline();
        var quarterTurns = Mathf.RoundToInt(rotation.eulerAngles.y / 90f);
        foreach (var (x, z) in shape.Coordinates(anchor.x, anchor.z, quarterTurns))
        {
            var blocked = !grid.IsWithinBounds(x, z) || grid.GetCell(x, z) is not EmptyCellAdapter;
            Draw(new Vector3(x, .56f, z), Quaternion.identity, blocked ? BlockedFootprintColor : FootprintColor,
                blocked ? "PlacementFootprintBlocked" : "PlacementFootprint", _outline);
        }
    }

    public void Show(GridFieldDatabaseAdapter grid, ConnectableCellBaseAdapter template, Vector3Int anchor,
        Quaternion rotation, HashSet<CellBaseAdapter> replacedOwners, ConnectableCellBaseAdapter replacing,
        ConveyorRouteRulesDomain.Route? worldRoute = null)
    {
        var localRoute = worldRoute is { } route
            ? ConveyorRouteRulesDomain.Rotate(route, -Mathf.RoundToInt(rotation.eulerAngles.y / 90f))
            : (ConveyorRouteRulesDomain.Route?)null;
        foreach (var port in template.Ports)
        {
            var facing = ConnectableCellBaseAdapter.PortDirection(port.Facing, rotation);
            var offset = Vector3.Scale(new Vector3(port.Cell.x, 0, port.Cell.y), template.transform.localScale);
            var position = anchor + Vector3Int.RoundToInt(rotation * offset);
            var other = position + facing;
            if (!grid.IsWithinBounds(other.x, other.z) ||
                grid.GetCell(other.x, other.z) is not ConnectableCellBaseAdapter neighbor ||
                replacedOwners.Contains(neighbor) || neighbor == replacing) continue;
            var use = localRoute is { } layout
                ? ConnectableCellBaseAdapter.RoutePortUse(port, layout)
                : template.EffectivePortUse(port);
            if (neighbor.FindConnectablePort(other, -facing, use, replacing) is not { } remote) continue;
            var remoteUse = neighbor.EffectivePortUse(remote);
            var crossingHasRoute = localRoute.HasValue;
            var neighborHasRoute = neighbor is CrossingCellAdapter crossing && crossing.LocalRoute.Inputs != 0;
            var input = CanTransfer(neighbor, remote, remoteUse, template, port, use, crossingHasRoute);
            var output = CanTransfer(template, port, use, neighbor, remote, remoteUse, neighborHasRoute);
            // 搬出路の二重矢印より上に接続方向を示し、ベルトに隠れないようにする。
            var edge = (Vector3)position + (Vector3)facing * .5f + Vector3.up * 1.95f;
            var side = input && output ? Vector3.Cross(Vector3.up, facing) * .19f : Vector3.zero;
            if (!input && !output) continue;
            _arrow ??= CreateArrow();
            if (input) Draw(edge - side, Quaternion.LookRotation(-facing), InputColor, "PlacementPortInput", _arrow);
            if (output) Draw(edge + side, Quaternion.LookRotation(facing), OutputColor, "PlacementPortOutput", _arrow);
        }
    }

    private static bool CanTransfer(ConnectableCellBaseAdapter source, CellPortDefinition output, CellPortUseDomain outputUse,
        ConnectableCellBaseAdapter target, CellPortDefinition input, CellPortUseDomain inputUse, bool crossingHasRoute)
    {
        if ((outputUse & CellPortUseDomain.Output) == 0 || (inputUse & CellPortUseDomain.Input) == 0 ||
            target is not IContainableApplication) return false;

        // 搬送路は前方へ送る。設備の在庫を取り出す向きは搬送路の後ろと経路指定済みの入力口に限る。
        return source switch
        {
            ConveyorCellAdapter => output.Facing == DirectionsDomain.Forward,
            CrossingCellAdapter or ConveyorJunctionCellAdapter => true,
            IExportableApplication => target switch
            {
                ConveyorCellAdapter => input.Facing == DirectionsDomain.Back,
                ConveyorJunctionCellAdapter => true,
                CrossingCellAdapter => crossingHasRoute,
                _ => false
            },
            _ => false
        };
    }

    private void Draw(Vector3 position, Quaternion rotation, Color color, string markerName, Mesh mesh)
    {
        if (_used == _markers.Count)
        {
            // 目印は必要になった数だけ作り、カーソル移動と回転では同じ部品を使う。
            _material ??= Resources.Load<Material>("PlacementPortMarker");
            var obj = new GameObject(markerName, typeof(MeshFilter), typeof(MeshRenderer));
            obj.transform.SetParent(_parent, false);
            var renderer = obj.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            _markers.Add((obj.GetComponent<MeshFilter>(), renderer));
        }
        var (filter, marker) = _markers[_used++];
        if (filter.sharedMesh != mesh) filter.sharedMesh = mesh;
        marker.gameObject.name = markerName;
        marker.transform.SetPositionAndRotation(position, rotation);
        _properties.SetColor(BaseColor, color);
        marker.SetPropertyBlock(_properties);
        marker.gameObject.SetActive(true);
    }

    private static Mesh CreateArrow()
    {
        // +Zを向く矢印。地面の上から見える面だけを作る。
        var mesh = new Mesh { name = "Placement Port Arrow" };
        mesh.vertices = new[]
        {
            new Vector3(-.07f, 0, -.21f), new Vector3(-.07f, 0, 0), new Vector3(.07f, 0, 0),
            new Vector3(.07f, 0, -.21f), new Vector3(-.17f, 0, 0), new Vector3(0, 0, .21f),
            new Vector3(.17f, 0, 0)
        };
        mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6 };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    private static Mesh CreateOutline()
    {
        // 枠の内側を開けて、セルと接続矢印が見えるようにする。
        const float edge = .46f;
        const float inner = .41f;
        var mesh = new Mesh { name = "Placement Footprint Outline" };
        mesh.vertices = new[]
        {
            new Vector3(-edge, 0, -edge), new Vector3(-edge, 0, edge), new Vector3(edge, 0, edge),
            new Vector3(edge, 0, -edge), new Vector3(-inner, 0, -inner), new Vector3(-inner, 0, inner),
            new Vector3(inner, 0, inner), new Vector3(inner, 0, -inner)
        };
        mesh.triangles = new[] { 0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5, 2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7 };
        mesh.RecalculateBounds();
        return mesh;
    }

    public void End()
    {
        for (var i = _used; i < _markers.Count; i++)
            _markers[i].Renderer.gameObject.SetActive(false);
    }

    public void Clear()
    {
        Begin();
        End();
    }

    public void DestroyMesh()
    {
        if (_arrow != null) Object.Destroy(_arrow);
        if (_outline != null) Object.Destroy(_outline);
    }
}
