using System;
using System.Linq;
using UnityEngine;

// What a rating says when pointed at, in the client's own tooltip panel. It adds a hover area to the object it is given.
internal sealed class NativeDraftNote
{
    private readonly GameObject host;
    private readonly BoxCollider area;
    private Func<string> heading, words;
    private Vector3 corner;
    private TooltipPanel panel;

    internal NativeDraftNote(GameObject host)
    {
        this.host = host;
        area = host.AddComponent<BoxCollider>();
        var hover = host.AddComponent<PegUIElement>();
        hover.AddEventListener(UIEventType.ROLLOVER, _ => Open());
        hover.AddEventListener(UIEventType.ROLLOUT, _ => Close());
    }

    // On every draw. over: where it listens; upperLeft: the panel's corner; both in the world.
    internal void Place(Bounds over, Vector3 upperLeft, Func<string> title, Func<string> text)
    {
        if (!host.activeSelf) host.SetActive(true);
        heading = title; words = text; corner = upperLeft;
        Vector3 scale = host.transform.lossyScale;
        area.center = host.transform.InverseTransformPoint(over.center);
        area.size = new Vector3(over.size.x / scale.x, Mathf.Max(.1f, over.size.y / scale.y), over.size.z / scale.z);
        if (panel != null) Move();
    }

    private void Open()
    {
        Close();
        var prefab = TooltipPanelManager.Get()?.m_tooltipPanelPrefab;
        if (prefab == null || words == null) return;
        panel = UnityEngine.Object.Instantiate(prefab);
        panel.Reset();
        panel.Initialize(heading(), words());
        panel.SetScale(TooltipPanel.FORGE_SCALE);
        ProfileFormKit.SetLayer(panel.gameObject, host.layer);
        Move();
    }

    private void Move()
    {
        Bounds shown = panel.m_background.GetComponentsInChildren<Renderer>().Select(part => part.bounds)
            .Aggregate((all, part) => { all.Encapsulate(part); return all; });
        panel.transform.position += corner - new Vector3(shown.min.x, shown.min.y, shown.max.z);
    }

    // Nothing to explain: the area stops listening too.
    internal void Hide()
    {
        Close();
        if (host.activeSelf) host.SetActive(false);
    }

    internal void Destroy()
    {
        Close();
        if (host != null) UnityEngine.Object.Destroy(host);
    }

    internal void Close()
    {
        if (panel != null) UnityEngine.Object.Destroy(panel.gameObject);
        panel = null;
    }
}
