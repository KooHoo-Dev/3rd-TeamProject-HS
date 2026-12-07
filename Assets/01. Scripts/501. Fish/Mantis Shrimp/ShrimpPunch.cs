using System;
using System.Collections;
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

    private void Start()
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
        if (other.CompareTag("Player") && canPunch)
        {
            Rigidbody2D bodyRb = other.transform.GetComponent<Rigidbody2D>();
            bool isRight = transform.GetComponentInParent<Transform>().position.x - other.transform.position.x < 0;
            float force = isRight ? knockbackForce : -knockbackForce;
            StartCoroutine(PlayPunchParticle());
            bodyRb.AddForce(new Vector2(direction.x, 0) * force, ForceMode2D.Impulse);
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