using Cysharp.Threading.Tasks;
using HelloServer;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace WeGotOne
{
    public class ButtonManager : MonoBehaviour
    {
        [SerializeField] private GameObject optionCanvas;
        [SerializeField] private GameObject gameCanvas;
        // 웹(WebGL)에서는 Application.Quit이 탭을 닫지 못하고 게임만 멈춰 프리징처럼 보여서 숨긴다.
        // 결과창(GameResultCanvas)의 ButtonManager에는 종료 버튼이 없어 비어 있다.
        [SerializeField] private GameObject exitButton;

#if UNITY_WEBGL && !UNITY_EDITOR
        private void Start()
        {
            if (exitButton != null)
                exitButton.SetActive(false);
        }
#endif

        public void OnMatching()
        {
            if(gameCanvas != null)
                gameCanvas.SetActive(true);
        }
        
        public void OnSettings()
        {
            if(optionCanvas != null)
                optionCanvas.SetActive(true);
        }
        
        public void OnExit()
        {
            Application.Quit();
        }
        
        public void OnMainMenu()
        {
            RoomClient.Instance.QuitGame().Forget();
            SceneManager.LoadScene("MainMenu");
        }
    }
}