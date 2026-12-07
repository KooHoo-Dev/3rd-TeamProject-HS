using TMPro;
using UnityEngine;

namespace HelloServer
{
    // 서버 종료 예고를 게임 화면에 보여 준다. 게임 씬 HUD에 놓고 글상자를 연결한다.
    // 글상자는 이 컴포넌트와 다른 오브젝트여야 한다(같으면 숨길 때 Update도 멈춘다).
    // 예고를 받기 전에는 글상자를 숨긴다. 0초가 되면 서버가 연결을 끊고 RoomClient가 메인 메뉴로 보낸다.
    public class ServerClosingNotice : MonoBehaviour
    {
        [Header("표시")]
        [SerializeField] private TMP_Text noticeText;

        private void Update()
        {
            float secondsLeft = RoomClient.Instance.SecondsUntilServerClose;
            bool hasNotice = secondsLeft >= 0f;

            noticeText.gameObject.SetActive(hasNotice);
            if (hasNotice == false) return;

            int totalSeconds = Mathf.CeilToInt(secondsLeft);
            noticeText.text = $"서버 종료까지 {totalSeconds / 60}:{totalSeconds % 60:00}";
        }
    }
}
