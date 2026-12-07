using UnityEditor;
using UnityEngine;

namespace WeGotOne.Editor
{
    // WebGL에서는 미리 읽지 않은 클립을 처음 Play()할 때 브라우저가 디코딩을 시작해서
    // 그 한 번이 늦거나 빠진다("Trying to get length of sound which is not loaded yet").
    // Assets/Sound 아래 클립은 WebGL 플랫폼 설정에서만 Preload Audio Data를 켠다. PC 기본 설정은 그대로 둔다.
    public class WebGLAudioPreloadPostprocessor : AssetPostprocessor
    {
        private const string SoundFolder = "Assets/Sound/";
        private const string WebGLPlatform = "WebGL";

        // 아래 설정 규칙을 바꾸면 이 숫자를 올린다. Unity가 Assets/Sound 클립을 스스로 다시 가져온다.
        public override uint GetVersion()
        {
            return 3;
        }

        private void OnPreprocessAudio()
        {
            if (assetPath.StartsWith(SoundFolder) == false)
            {
                return;
            }

            AudioImporter importer = (AudioImporter)assetImporter;

            // 압축 형식·샘플레이트는 Unity가 주는 WebGL 값(AAC, 샘플레이트 최적화)을 그대로 쓴다.
            // 샘플레이트를 기본 설정(Preserve)으로 바꾸면 Unity가 SetOverrideSampleSettings를 거부한다.
            AudioImporterSampleSettings settings = importer.GetOverrideSampleSettings(WebGLPlatform);
            settings.preloadAudioData = true;
            if (importer.SetOverrideSampleSettings(WebGLPlatform, settings) == false)
            {
                Debug.LogWarning($"[WebGLAudioPreload] WebGL 오버라이드를 쓰지 못했습니다: {assetPath}");
            }
        }
    }
}
