using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

internal sealed class PlacementPortPreviewAdapter
{
    private static readonly int BaseColor = Shader.PropertyToID("_BaseColor");
    private static readonly Color InputColor = new(.08f, .75f, 1f);
    private static readonly Color OutputColor = new(1f, .49f, .08f);
    private readonly List<MeshRenderer> _markers = new();
    private readonly MaterialPropertyBlock _properties = new();
    private readonly Transform _parent;
    private Mesh _arrow;
    private Material _material;
    private int _used;

    public PlacementPortPreviewAdapter(Transform parent) => _parent = parent;

    public void Begin() => _used = 0;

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
            var edge = (Vector3)position + (Vector3)facing * .5f + Vector3.up * .58f;
            var side = input && output ? Vector3.Cross(Vector3.up, facing) * .19f : Vector3.zero;
            if (input) Draw(edge - side, -facing, InputColor, "PlacementPortInput");
            if (output) Draw(edge + side, facing, OutputColor, "PlacementPortOutput");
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

    private void Draw(Vector3 position, Vector3Int facing, Color color, string markerName)
    {
        if (_used == _markers.Count)
        {
            // 目印は必要になった数だけ作り、カーソル移動と回転では同じ部品を使う。
            _material ??= Resources.Load<Material>("PlacementPortMarker");
            _arrow ??= CreateArrow();
            var obj = new GameObject(markerName, typeof(MeshFilter), typeof(MeshRenderer));
            obj.transform.SetParent(_parent, false);
            obj.GetComponent<MeshFilter>().sharedMesh = _arrow;
            var renderer = obj.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            _markers.Add(renderer);
        }
        var marker = _markers[_used++];
        marker.gameObject.name = markerName;
        marker.transform.SetPositionAndRotation(position, Quaternion.LookRotation(facing));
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

    public void End()
    {
        for (var i = _used; i < _markers.Count; i++)
            _markers[i].gameObject.SetActive(false);
    }

    public void Clear()
    {
        Begin();
        End();
    }

    public void DestroyMesh()
    {
        if (_arrow != null) Object.Destroy(_arrow);
    }
}
