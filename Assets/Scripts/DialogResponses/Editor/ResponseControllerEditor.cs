using UnityEditor;
using UnityEngine;

namespace DialogFlow.DialogResponses.Editor
{
    [CustomEditor(typeof(ResponseController))]
    public sealed class ResponseControllerEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();

            EditorGUILayout.Space();

            var controller = (ResponseController)target;

            using (new EditorGUI.DisabledScope(Application.isPlaying == false))
            {
                if (GUILayout.Button("Generate (Play Mode)"))
                {
                    controller.GenerateFromTestInput();
                }
            }

            if (!Application.isPlaying)
            {
                EditorGUILayout.HelpBox("Enter Play Mode to use Generate. This keeps Phase 1 simple (it plays AudioClips via AudioSource and shows subtitles via TMP_Text).", MessageType.Info);
            }
        }
    }
}
