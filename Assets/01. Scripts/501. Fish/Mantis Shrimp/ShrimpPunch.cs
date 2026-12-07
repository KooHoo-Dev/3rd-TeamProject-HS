using System;
using System.Collections;
using HelloServer;
using UnityEngine;
using WeGotOne.Fish_Interface;

public class ShrimpPunch : MonoBehaviour
{
    [SerializeField] private float knockbackForce;
    [SerializeField] private Vector3 direction;
    [SerializeField] private ParticleSystem punchParticle;
    [SerializeField] private float punchTime;
    
    private bool canPunch;
    private FishStateManager manager;

    // 게스트가 fishPunched 이벤트로 PlayPunchEffect를 부를 수 있도록 Start가 아니라 Awake에서 찾는다.
    private void Awake()
    {
        manager = GetComponentInParent<FishStateManager>();
    }

    private void Update()
    {
        if (manager.CurrentState is FishFaintState or FishExhaustedState)
        {
            canPunch = false;
            return;
        }

        canPunch = true;
    }

    private void OnTriggerEnter2D(Collider2D other)
    {
        // 게스트 화면의 플레이어 몸은 키네마틱이라 AddForce가 듣지 않고, 날아가는 위치는 호스트 스냅샷으로 온다.
        // 게스트는 펀치를 스스로 판정하지 않고 호스트의 fishPunched 이벤트로 파티클만 보여 준다.
        if (manager.CanRunLocalGameLogic == false)
            return;

        if (other.CompareTag("Player") && canPunch)
        {
            Rigidbody2D bodyRb = other.transform.GetComponent<Rigidbody2D>();
            bool isRight = transform.GetComponentInParent<Transform>().position.x - other.transform.position.x < 0;
            float force = isRight ? knockbackForce : -knockbackForce;
            PlayPunchEffect();
            bodyRb.AddForce(new Vector2(direction.x, 0) * force, ForceMode2D.Impulse);
        }
    }

    // 펀치 파티클. 호스트가 부르면 게스트에게도 알리고, 게스트가 그 이벤트로 부르면 SendEvent가 무시한다.
    public void PlayPunchEffect()
    {
        StartCoroutine(PlayPunchParticle());

        if (RoomClient.IsInitialized)
        {
            RoomClient.Instance.SendEvent(new GameEvent
            {
                Kind = "fishPunched",
                WorldItemId = manager.WorldItem.WorldItemId,
            });
        }
    }

    private IEnumerator PlayPunchParticle()
    {
        if (punchParticle == null)
            yield break;
        if (punchParticle.isPlaying)
            yield break;

        if(punchParticle)
            punchParticle.gameObject.SetActive(true);
        yield return new WaitForSeconds(punchTime);
        if(punchParticle)
            punchParticle.gameObject.SetActive(false);
    }
}