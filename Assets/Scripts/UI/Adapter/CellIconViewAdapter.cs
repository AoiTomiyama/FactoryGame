using UnityEngine;

[RequireComponent(typeof(SpriteRenderer))]
public sealed class CellIconViewAdapter : MonoBehaviour
{
    [SerializeField] private SpriteRenderer iconRenderer;
    private Camera _camera;

    public void SetIcon(Sprite icon)
    {
        iconRenderer.sprite = icon;
        gameObject.SetActive(icon != null);
    }

    private void OnEnable() => _camera = Camera.main;

    private void LateUpdate()
    {
        if (_camera == null) _camera = Camera.main;
        if (_camera != null) transform.rotation = _camera.transform.rotation;
    }
}
