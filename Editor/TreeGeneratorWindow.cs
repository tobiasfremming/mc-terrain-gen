using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Marching Cubes / Tree Generator: the sliders of a TreeRecipe. In Play mode in TreeLab the trees follow the sliders.
// The window edits its own copy: presets and saved recipes change only through Save. Everything here can be undone (Ctrl+Z),
// also starting from another tree.
public class TreeGeneratorWindow : EditorWindow
{
    const string kScene = "Assets/TerrainGen/Scenes/TreeLab.unity", kFolder = "Assets/TerrainGen/Config/Trees";

    [SerializeField] TreeRecipe _work;
    [SerializeField] TreeRecipe _from;          // what the reset buttons go back to
    [SerializeField] string _fromName = "Oak";
    [SerializeField] TreeRecipeAsset _asset;    // the saved recipe being edited, if any
    [SerializeField] int _seed = 1;
    [SerializeField] bool _started;
    Vector2 _scroll;

    [MenuItem("Marching Cubes/Tree Generator")]
    static void Open() => GetWindow<TreeGeneratorWindow>("Tree Generator").minSize = new Vector2(360f, 400f);

    void OnEnable()
    {
        if (_started) return;   // a reload or a restart of Unity keeps the work
        _started = true;
        _work = TreePresets.Get("Oak");
        _from = _work.Copy();
    }

    void OnInspectorUpdate() { if (Application.isPlaying) Repaint(); }   // the status line

    void OnGUI()
    {
        Toolbar();
        var so = new SerializedObject(this);
        SerializedProperty work = so.FindProperty(nameof(_work)), from = so.FindProperty(nameof(_from));
        _scroll = EditorGUILayout.BeginScrollView(_scroll);
        SerializedProperty p = work.Copy(), end = work.GetEndProperty();
        for (bool enter = true; p.NextVisible(enter) && !SerializedProperty.EqualContents(p, end); enter = false)
            Row(p, from.FindPropertyRelative(p.name));
        EditorGUILayout.EndScrollView();
        so.ApplyModifiedProperties();   // records the undo step
        if (TreeLab.Instance != null) TreeLab.Instance.Show(_work, (uint)Mathf.Max(0, _seed));
    }

    void Toolbar()
    {
        using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
        {
            if (GUILayout.Button("Start from: " + _fromName, EditorStyles.toolbarDropDown)) StartMenu();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Save", EditorStyles.toolbarButton)) Save();
            if (GUILayout.Button("Save as...", EditorStyles.toolbarButton)) SaveAs();
        }
        using (new EditorGUILayout.HorizontalScope())
        {
            EditorGUI.BeginChangeCheck();
            int seed = EditorGUILayout.IntField(new GUIContent("Seed", "The same recipe and seed always give the same tree."), _seed);
            if (GUILayout.Button("Other trees", GUILayout.Width(90f))) seed = _seed + 10;
            if (EditorGUI.EndChangeCheck()) { Undo.RecordObject(this, "Tree seed"); _seed = Mathf.Max(0, seed); }
        }
        if (TreeLab.Instance != null) EditorGUILayout.HelpBox(TreeLab.Instance.Status, MessageType.None);
        else if (Application.isPlaying) EditorGUILayout.HelpBox("This scene has no TreeLab.", MessageType.Info);
        else if (GUILayout.Button("Open the tree lab and press Play") && EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
        {
            EditorSceneManager.OpenScene(kScene);
            EditorApplication.EnterPlaymode();
        }
    }

    // One control, with a reset button when it differs from where the recipe started.
    static void Row(SerializedProperty p, SerializedProperty from)
    {
        using (new EditorGUILayout.HorizontalScope())
        {
            if (p.isArray && p.propertyType == SerializedPropertyType.Generic) Bars(p);
            else EditorGUILayout.PropertyField(p);
            bool changed = from != null && !SerializedProperty.DataEquals(p, from);
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(24f)))
            {
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(!changed))
                    if (GUILayout.Button(new GUIContent(changed ? "↺" : " ", "Reset this one"), EditorStyles.miniButton, GUILayout.Width(22f)))
                        Reset(p, from);
            }
        }
    }

    static void Reset(SerializedProperty p, SerializedProperty from)
    {
        switch (p.propertyType)
        {
            case SerializedPropertyType.Float: p.floatValue = from.floatValue; break;
            case SerializedPropertyType.Integer: p.intValue = from.intValue; break;
            case SerializedPropertyType.Enum: p.enumValueIndex = from.enumValueIndex; break;
            case SerializedPropertyType.Generic:
                p.arraySize = from.arraySize;
                for (int i = 0; i < from.arraySize; i++) p.GetArrayElementAtIndex(i).floatValue = from.GetArrayElementAtIndex(i).floatValue;
                break;
        }
    }

    // An outline as a row of standing sliders: left = lowest, right = top.
    static void Bars(SerializedProperty p)
    {
        using (new EditorGUILayout.VerticalScope())
        {
            EditorGUILayout.LabelField(new GUIContent(p.displayName + "   (left: lowest, right: top)", p.tooltip));
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Space(18f);
                for (int i = 0; i < p.arraySize; i++)
                {
                    SerializedProperty e = p.GetArrayElementAtIndex(i);
                    EditorGUI.BeginChangeCheck();
                    float v = GUILayout.VerticalSlider(e.floatValue, 1.5f, 0f, GUILayout.Height(60f), GUILayout.Width(26f));
                    if (EditorGUI.EndChangeCheck()) e.floatValue = v;
                }
                GUILayout.FlexibleSpace();
            }
        }
    }

    void StartMenu()
    {
        var menu = new GenericMenu();
        foreach (string name in TreePresets.Names) menu.AddItem(new GUIContent(name), false, () => StartFrom(TreePresets.Get(name), name, null));
        string[] saved = AssetDatabase.FindAssets("t:TreeRecipeAsset");
        if (saved.Length > 0) menu.AddSeparator("");
        foreach (string guid in saved)
        {
            var a = AssetDatabase.LoadAssetAtPath<TreeRecipeAsset>(AssetDatabase.GUIDToAssetPath(guid));
            if (a != null) menu.AddItem(new GUIContent("Saved/" + a.name), a == _asset, () => StartFrom(a.recipe, a.name, a));
        }
        menu.ShowAsContext();
    }

    void StartFrom(TreeRecipe r, string name, TreeRecipeAsset asset)
    {
        Undo.RecordObject(this, "Start from " + name);
        _work = r.Copy();
        _from = r.Copy();
        _fromName = name;
        _asset = asset;
        if (asset != null) _seed = (int)asset.seed;
        Repaint();
    }

    void Save()
    {
        if (_asset == null) { SaveAs(); return; }
        if (!EditorUtility.DisplayDialog("Save tree recipe", "Replace the saved recipe '" + _asset.name + "' with these settings?", "Replace", "Cancel")) return;
        Undo.RecordObject(_asset, "Save tree recipe");
        Write(_asset);
    }

    void SaveAs()
    {
        if (!AssetDatabase.IsValidFolder(kFolder)) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", "Trees");
        string path = EditorUtility.SaveFilePanelInProject("Save tree recipe", _asset != null ? _asset.name : "New tree", "asset", "Name the tree", kFolder);
        if (string.IsNullOrEmpty(path)) return;
        var old = AssetDatabase.LoadAssetAtPath<TreeRecipeAsset>(path);   // the file panel has asked about replacing it
        if (old == null)
        {
            if (File.Exists(path)) { EditorUtility.DisplayDialog("Save tree recipe", "That name belongs to another kind of asset. Pick another.", "OK"); return; }
            old = CreateInstance<TreeRecipeAsset>();
            AssetDatabase.CreateAsset(old, path);
        }
        else Undo.RecordObject(old, "Save tree recipe");
        Write(old);
    }

    void Write(TreeRecipeAsset asset)
    {
        asset.recipe = _work.Copy();
        asset.seed = (uint)_seed;
        EditorUtility.SetDirty(asset);
        AssetDatabase.SaveAssetIfDirty(asset);
        Undo.RecordObject(this, "Save tree recipe");
        _from = _work.Copy();
        _fromName = asset.name;
        _asset = asset;
    }
}
