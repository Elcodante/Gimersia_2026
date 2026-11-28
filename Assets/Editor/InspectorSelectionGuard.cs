#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Prevents Unity Editor Inspector MissingReferenceException / SerializedObjectNotCreatableException
/// when dynamically spawned UI objects or unloaded scene objects remain in Selection across
/// Play Mode transitions, scene switches, or assembly reloads.
/// </summary>
[InitializeOnLoad]
internal static class InspectorSelectionGuard
{
    static InspectorSelectionGuard()
    {
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        EditorSceneManager.sceneOpened += OnSceneOpened;
        AssemblyReloadEvents.afterAssemblyReload += SanitizeInspectorState;
        EditorApplication.delayCall += SanitizeInspectorState;
    }

    private static void OnPlayModeStateChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.ExitingPlayMode)
        {
            ClearRuntimeOnlySelection();
            EditorApplication.delayCall += SanitizeInspectorState;
        }
        else if (state == PlayModeStateChange.EnteredEditMode || state == PlayModeStateChange.EnteredPlayMode)
        {
            SanitizeInspectorState();
            EditorApplication.delayCall += SanitizeInspectorState;
        }
    }

    private static void OnSceneOpened(Scene scene, OpenSceneMode mode)
    {
        EditorApplication.delayCall += SanitizeInspectorState;
    }

    private static void ClearRuntimeOnlySelection()
    {
        Object[] current = Selection.objects;
        if (current == null || current.Length == 0) return;

        bool changed = false;
        List<Object> kept = new List<Object>(current.Length);

        for (int i = 0; i < current.Length; i++)
        {
            Object obj = current[i];
            if (obj == null)
            {
                changed = true;
                continue;
            }

            if (obj is GameObject go && IsRuntimeOnlyObject(go))
            {
                changed = true;
                continue;
            }

            if (obj is Component comp && (comp.gameObject == null || IsRuntimeOnlyObject(comp.gameObject)))
            {
                changed = true;
                continue;
            }

            kept.Add(obj);
        }

        if (changed)
        {
            Selection.objects = kept.ToArray();
            ActiveEditorTracker.sharedTracker.ForceRebuild();
        }
    }

    private static bool IsRuntimeOnlyObject(GameObject go)
    {
        if (!go.scene.IsValid() || go.scene.name == "DontDestroyOnLoad") return true;
        if (EditorUtility.IsPersistent(go)) return false;

        GlobalObjectId id = GlobalObjectId.GetGlobalObjectIdSlow(go);
        return id.identifierType == 0;
    }

    private static void SanitizeInspectorState()
    {
        Object[] current = Selection.objects;
        if (current != null && current.Length > 0)
        {
            bool hasNull = false;
            List<Object> valid = new List<Object>(current.Length);
            for (int i = 0; i < current.Length; i++)
            {
                if (current[i] == null)
                {
                    hasNull = true;
                }
                else
                {
                    valid.Add(current[i]);
                }
            }

            if (hasNull)
            {
                Selection.objects = valid.ToArray();
                ActiveEditorTracker.sharedTracker.ForceRebuild();
                return;
            }
        }

        Editor[] activeEditors = ActiveEditorTracker.sharedTracker.activeEditors;
        if (activeEditors != null)
        {
            for (int i = 0; i < activeEditors.Length; i++)
            {
                Editor ed = activeEditors[i];
                if (ed == null || ed.target == null || HasNullTarget(ed.targets))
                {
                    ActiveEditorTracker.sharedTracker.ForceRebuild();
                    break;
                }
            }
        }
    }

    private static bool HasNullTarget(Object[] targets)
    {
        if (targets == null) return true;
        for (int i = 0; i < targets.Length; i++)
        {
            if (targets[i] == null) return true;
        }
        return false;
    }
}
#endif
