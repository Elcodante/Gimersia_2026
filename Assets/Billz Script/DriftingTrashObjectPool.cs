using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

/// <summary>
/// Object Pool ukuran tetap untuk DriftingTrashItem.
/// - Pre-warm 1x saat start: nol Instantiate/Destroy selama bermain (WebGL-friendly).
/// - Otomatis membersihkan komponen NetworkObject/TrashObstacle jika prefab yang dipakai juga dipakai sebagai sampah statis.
/// - Otomatis menandai tag "Sampah" dan PhysicsMaterial licin agar benturan kapal berjalan natural.
/// </summary>
public sealed class DriftingTrashObjectPool
{
    private static PhysicsMaterial sharedSlideMaterial;

    private readonly DriftingTrashItem[] slots;
    private readonly bool[] inUse;
    private readonly byte[] slotVariants;
    private int nextAcquireCursor;

    public int Capacity => slots != null ? slots.Length : 0;
    public int ActiveCount { get; private set; }
    public int VariantCount { get; private set; }

    public DriftingTrashObjectPool(
        GameObject[] prefabVariants,
        float visualScale,
        float mass,
        int capacity,
        Transform parentContainer)
    {
        int safeCapacity = Mathf.Clamp(capacity, 2, 32);
        float safeScale = Mathf.Max(0.1f, visualScale);
        float safeMass = Mathf.Max(0.5f, mass);

        slots = new DriftingTrashItem[safeCapacity];
        inUse = new bool[safeCapacity];
        slotVariants = new byte[safeCapacity];
        nextAcquireCursor = 0;

        List<GameObject> validPrefabs = new List<GameObject>(8);
        if (prefabVariants != null)
        {
            for (int i = 0; i < prefabVariants.Length; i++)
            {
                if (prefabVariants[i] != null)
                {
                    validPrefabs.Add(prefabVariants[i]);
                }
            }
        }

        VariantCount = Mathf.Max(1, validPrefabs.Count);

        if (sharedSlideMaterial == null)
        {
            sharedSlideMaterial = new PhysicsMaterial("DriftingTrashSlide")
            {
                dynamicFriction = 0.05f,
                staticFriction = 0.05f,
                bounciness = 0.12f,
                frictionCombine = PhysicsMaterialCombine.Minimum,
                bounceCombine = PhysicsMaterialCombine.Average
            };
        }

        for (int i = 0; i < safeCapacity; i++)
        {
            byte variantIdx = (byte)(i % VariantCount);
            GameObject chosen = validPrefabs.Count > 0 ? validPrefabs[variantIdx] : null;
            DriftingTrashItem item = CreateSlot(i, chosen, safeScale, safeMass, parentContainer);

            item.ForceDeactivate();
            slots[i] = item;
            inUse[i] = false;
            slotVariants[i] = variantIdx;
        }
    }

    public bool TryAcquire(out int slotIndex, out byte variantIndex, out DriftingTrashItem item)
    {
        int count = slots.Length;
        for (int offset = 0; offset < count; offset++)
        {
            int idx = (nextAcquireCursor + offset) % count;
            if (!inUse[idx] && slots[idx] != null)
            {
                inUse[idx] = true;
                ActiveCount++;
                nextAcquireCursor = (idx + 1) % count;
                slotIndex = idx;
                variantIndex = slotVariants[idx];
                item = slots[idx];
                return true;
            }
        }

        slotIndex = -1;
        variantIndex = 0;
        item = null;
        return false;
    }

    public DriftingTrashItem GetSlot(int slotIndex)
    {
        if (slotIndex < 0 || slotIndex >= slots.Length) return null;
        return slots[slotIndex];
    }

    public DriftingTrashItem MarkSlotActive(int slotIndex)
    {
        DriftingTrashItem item = GetSlot(slotIndex);
        if (item == null) return null;

        if (!inUse[slotIndex])
        {
            inUse[slotIndex] = true;
            ActiveCount++;
        }

        return item;
    }

    public void Release(DriftingTrashItem item)
    {
        if (item == null) return;

        int idx = item.SlotIndex;
        if (idx >= 0 && idx < slots.Length && inUse[idx])
        {
            inUse[idx] = false;
            ActiveCount = Mathf.Max(0, ActiveCount - 1);
        }
    }

    public void ReleaseAll()
    {
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] != null)
            {
                slots[i].ForceDeactivate();
            }
            inUse[i] = false;
        }
        ActiveCount = 0;
    }

    private static DriftingTrashItem CreateSlot(
        int slotIndex,
        GameObject prefab,
        float scaleMultiplier,
        float mass,
        Transform parent)
    {
        GameObject root = new GameObject($"DriftingTrash_Pool_{slotIndex}");
        root.transform.SetParent(parent, false);
        AssignTrashTagSafe(root);

        Rigidbody rb = root.AddComponent<Rigidbody>();
        rb.mass = mass;
        rb.useGravity = false;
        rb.linearDamping = 0f;
        rb.angularDamping = 1.5f;
        rb.constraints = RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.isKinematic = true;

        GameObject visual;
        if (prefab != null)
        {
            visual = Object.Instantiate(prefab, root.transform);
            visual.name = prefab.name;
            visual.transform.localPosition = Vector3.zero;
            visual.transform.localRotation = Quaternion.identity;
            visual.transform.localScale = prefab.transform.localScale * scaleMultiplier;
            StripIncompatibleScripts(visual);
        }
        else
        {
            visual = GameObject.CreatePrimitive(PrimitiveType.Cube);
            visual.name = "FallbackTrashBox";
            visual.transform.SetParent(root.transform, false);
            visual.transform.localScale = new Vector3(1.1f, 0.7f, 1.3f) * scaleMultiplier;
        }

        List<Collider> colliders = PrepareColliders(root, visual);
        DriftingTrashItem item = root.AddComponent<DriftingTrashItem>();
        item.Configure(slotIndex, rb, colliders.ToArray(), visual.transform);
        return item;
    }

    private static void StripIncompatibleScripts(GameObject go)
    {
        // Hapus komponen dependen (mis. HookableSweepHighlight yang mewajibkan HookableTarget) lebih dulu
        // agar Object.DestroyImmediate tidak memicu error RequireComponent di Console.
        HookableSweepHighlight[] highlights = go.GetComponentsInChildren<HookableSweepHighlight>(true);
        for (int i = 0; i < highlights.Length; i++)
        {
            if (highlights[i] != null)
            {
                Object.DestroyImmediate(highlights[i]);
            }
        }

        // Hapus NetworkBehaviour, NetworkObject, dan MonoBehaviour dalam urutan aman terhadap RequireComponent
        for (int pass = 0; pass < 4; pass++)
        {
            MonoBehaviour[] behaviours = go.GetComponentsInChildren<MonoBehaviour>(true);
            if (behaviours.Length == 0) break;

            bool removedAny = false;
            for (int i = behaviours.Length - 1; i >= 0; i--)
            {
                MonoBehaviour mb = behaviours[i];
                if (mb == null || HasActiveDependent(mb, behaviours)) continue;
                Object.DestroyImmediate(mb);
                removedAny = true;
            }

            if (!removedAny) break;
        }

        NetworkObject[] netObjects = go.GetComponentsInChildren<NetworkObject>(true);
        for (int i = 0; i < netObjects.Length; i++)
        {
            if (netObjects[i] != null)
            {
                Object.DestroyImmediate(netObjects[i]);
            }
        }

        Rigidbody[] bodies = go.GetComponentsInChildren<Rigidbody>(true);
        for (int i = 0; i < bodies.Length; i++)
        {
            if (bodies[i] != null)
            {
                Object.DestroyImmediate(bodies[i]);
            }
        }
    }

    private static bool HasActiveDependent(MonoBehaviour candidate, MonoBehaviour[] allBehaviours)
    {
        System.Type candidateType = candidate.GetType();
        GameObject owner = candidate.gameObject;

        for (int i = 0; i < allBehaviours.Length; i++)
        {
            MonoBehaviour other = allBehaviours[i];
            if (other == null || other == candidate || other.gameObject != owner) continue;

            object[] attrs = other.GetType().GetCustomAttributes(typeof(RequireComponent), true);
            for (int a = 0; a < attrs.Length; a++)
            {
                RequireComponent req = (RequireComponent)attrs[a];
                if ((req.m_Type0 != null && req.m_Type0.IsAssignableFrom(candidateType)) ||
                    (req.m_Type1 != null && req.m_Type1.IsAssignableFrom(candidateType)) ||
                    (req.m_Type2 != null && req.m_Type2.IsAssignableFrom(candidateType)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static List<Collider> PrepareColliders(GameObject root, GameObject visual)
    {
        List<Collider> result = new List<Collider>(4);
        Collider[] existing = visual.GetComponentsInChildren<Collider>(true);

        for (int i = 0; i < existing.Length; i++)
        {
            Collider col = existing[i];
            if (col == null || col.isTrigger) continue;

            if (col is MeshCollider mc && !mc.convex)
            {
                mc.convex = true;
            }

            col.sharedMaterial = sharedSlideMaterial;
            AssignTrashTagSafe(col.gameObject);
            result.Add(col);
        }

        // Jika prefab visual belum punya collider sama sekali, buat BoxCollider otomatis sesuai ukuran mesh
        if (result.Count == 0)
        {
            Bounds combined = new Bounds(root.transform.position, Vector3.one);
            Renderer[] renderers = visual.GetComponentsInChildren<Renderer>(true);
            bool hasBounds = false;
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] == null) continue;
                if (!hasBounds)
                {
                    combined = renderers[i].bounds;
                    hasBounds = true;
                }
                else
                {
                    combined.Encapsulate(renderers[i].bounds);
                }
            }

            BoxCollider fallbackBox = root.AddComponent<BoxCollider>();
            fallbackBox.center = root.transform.InverseTransformPoint(combined.center);
            fallbackBox.size = Vector3.Max(combined.size, new Vector3(0.4f, 0.4f, 0.4f));
            fallbackBox.sharedMaterial = sharedSlideMaterial;
            result.Add(fallbackBox);
        }

        return result;
    }

    private static void AssignTrashTagSafe(GameObject target)
    {
        try
        {
            target.tag = "Sampah";
        }
        catch
        {
            // Abaikan jika tag belum terdaftar di TagManager
        }
    }
}