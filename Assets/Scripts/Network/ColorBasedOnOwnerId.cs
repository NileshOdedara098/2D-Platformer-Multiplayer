using Unity.Netcode;
using UnityEngine;

[RequireComponent(typeof(SpriteRenderer))]
public class ColorBasedOnOwnerId : NetworkBehaviour
{
    // High-contrast, colorblind-friendly player palette (never crushes to black).
    private static readonly Color[] PlayerPalette =
    {
        new Color(0.20f, 0.85f, 1.00f, 1f), // Bright Cyan
        new Color(1.00f, 0.42f, 0.35f, 1f), // Coral Red
        new Color(1.00f, 0.84f, 0.25f, 1f), // Warm Gold
        new Color(0.36f, 0.92f, 0.56f, 1f), // Mint Green
        new Color(0.75f, 0.52f, 1.00f, 1f), // Soft Violet
        new Color(1.00f, 0.62f, 0.24f, 1f), // Tangerine
    };

    private SpriteRenderer cachedRenderer;

    void Awake()
    {
        cachedRenderer = GetComponent<SpriteRenderer>();
    }

    public override void OnNetworkSpawn()
    {
        base.OnNetworkSpawn();
        SetColorBasedOnOwner();
    }

    protected override void OnOwnershipChanged(ulong previous, ulong current)
    {
        SetColorBasedOnOwner();
    }

    void SetColorBasedOnOwner()
    {
#if !UNITY_SERVER
        if (cachedRenderer == null)
            cachedRenderer = GetComponent<SpriteRenderer>();
        if (cachedRenderer == null)
            return;

        // Assign SpriteRenderer.color directly (avoids leaking material instances and
        // avoids double-multiplying SpriteRenderer.color * material.color).
        cachedRenderer.color = GetColorForOwner(OwnerClientId);
#endif
    }

    public static Color GetColorForOwner(ulong ownerClientId)
    {
        if (ownerClientId < (ulong)PlayerPalette.Length)
            return PlayerPalette[ownerClientId];

        // Deterministic golden-angle fallback without mutating global UnityEngine.Random.
        float hue = Mathf.Repeat(ownerClientId * 0.61803398875f, 1f);
        return Color.HSVToRGB(hue, 0.72f, 0.98f);
    }
}
