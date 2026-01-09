# FormerlySerializedAs Scanner (Editor Tool)

This editor tool helps you find **prefabs/scenes (and optionally ScriptableObjects)** that still contain **legacy serialized field names** that are currently being migrated by Unity via `[FormerlySerializedAs]`.

Once all impacted assets are reserialized and the scanner reports **0 hits**, it becomes safe to remove the `[FormerlySerializedAs]` attributes from code (in a follow-up commit).

---

## What it does

- Reflects all loaded assemblies to collect every field decorated with:
  - `UnityEngine.Serialization.FormerlySerializedAsAttribute`
- Builds rename mappings:
  - `oldName` (from the attribute) → `newFieldName` (current C# field name)
- Scans **YAML text assets** for occurrences of the legacy key:
  - looks for `\noldName:` or `\n  oldName:`

If a match is found, it reports the asset as **needing a reserialize/update**.

---

## Where the code is

- Window: `Assets/UnityUtils/Scripts/EditorTools/Serialization/Editor/FormerlySerializedAsReserializeWindow.cs`
- Menu: **Tools → Serialization → FormerlySerializedAs Scanner**

---

## Requirements / important notes

### 1) Force Text serialization is strongly recommended
This scanner works by reading asset files as text (YAML). For best results:

- **Project Settings → Editor → Asset Serialization → Mode = Force Text**

If your assets are binary, this tool may not be able to detect old keys reliably.

### 2) “Hits” mean the asset still contains old serialized keys
A hit typically means:

- that prefab/scene (or `.asset`) still has serialized data stored under an **old field name**
- Unity is currently relying on `[FormerlySerializedAs]` to load it into the new field

---

## How to use

1. Open the window:
   - **Tools → Serialization → FormerlySerializedAs Scanner**

2. Choose scope options:
   - **Include ScriptableObjects (.asset)** (optional)
   - **Limit to folder prefix** (defaults to `Assets/_Main`)

3. Scan:
   - **Scan Prefabs**
   - **Scan Scenes**
   - **Scan Everything**

4. If there are results, click:
   - **Force Reserialize (flagged assets)**

5. Re-scan until:
   - **Hits: 0**

---

## Recommended workflow to remove `[FormerlySerializedAs]` safely

1. Run the scanner and **Force Reserialize** until hits are **0**.
2. Commit the reserialized assets.
3. Remove `[FormerlySerializedAs]` attributes from code.
4. Re-open a few representative scenes/prefabs (or run CI) to confirm nothing broke.

Keeping (2) and (3) as separate commits makes it easy to rollback if needed.

---

## Common gotchas

- **Nested prefabs / overrides**: scene instances can hold overrides that still store old keys, so always scan scenes too.
- **Missing scripts**: assets with missing MonoBehaviours might still contain old keys; the YAML scan can still flag them, but they can’t be “validated” by reflection.
- **False positives**: the scan matches YAML key patterns; it’s conservative, but any pure-text scan can theoretically match unrelated data.

---

## Troubleshooting

- Scanner shows 0 hits but you still want to be extra safe:
  - temporarily keep attributes for one release, or
  - broaden scope (disable folder limit, include ScriptableObjects)
- Scanner finds many `.asset` files but they don’t change after reserialize:
  - check that serialization is **Force Text** and try again

---

## Extending the tool (ideas)

- Export results to CSV/JSON
- Scan additional asset types (AnimatorControllers, materials, etc.)
- Add a “deep scan” mode using `SerializedObject` (slower, potentially fewer false positives)

