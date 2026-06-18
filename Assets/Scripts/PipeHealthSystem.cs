using UnityEngine;

public class PipeHealthSystem : MonoBehaviour
{
    [Header("Connections")]
    public IotConnection1 iotManager;
    public ParticleSystem waterLeakParticles; // NEW: Drag your Particle System here!

    [Header("Health Settings")]
    public float maxHealth = 100f;
    public float currentHealth;
    public float safeFlowLimit = 75f;
    public float damagePerSecond = 10f;

    // Changed to an array to catch the child objects safely without crashing
    private MeshRenderer[] pipeRenderers;
    private Color cleanColor = Color.white;
    private Color rustColor = new Color(0.4f, 0.2f, 0f);
    private Rigidbody rb;
    private bool isBroken = false;

    void Start()
    {
        currentHealth = maxHealth;

        // This safely searches the parent AND all children for the 3D meshes
        pipeRenderers = GetComponentsInChildren<MeshRenderer>();
        rb = GetComponent<Rigidbody>();

        if (waterLeakParticles != null)
        {
            waterLeakParticles.Stop(); // Ensure it's not leaking at the start
        }
    }

    void Update()
    {
        if (isBroken || iotManager == null) return;

        float currentFlow = iotManager.simulatedFlowRate;

        if (currentFlow > safeFlowLimit)
        {
            currentHealth -= damagePerSecond * Time.deltaTime;

            // Visual feedback: Blend color
            float healthPercentage = Mathf.Clamp01(currentHealth / maxHealth);
            Color currentColor = Color.Lerp(rustColor, cleanColor, healthPercentage);

            // Apply the rust safely to all pieces of the pipe
            foreach (var renderer in pipeRenderers)
            {
                if (renderer != null && renderer.material.HasProperty("_Color"))
                {
                    renderer.material.color = currentColor;
                }
            }

            if (currentHealth <= 0)
            {
                TriggerPipeFailure();
            }
        }
    }

    void TriggerPipeFailure()
    {
        isBroken = true;

        // 1. Break the pipe off!
        if (rb != null)
        {
            rb.isKinematic = false;
            rb.useGravity = true;
            // Add a slight downward force so it physically snaps off the valve
            rb.AddForce(Vector3.down * 2f, ForceMode.Impulse);
        }

        // 2. Start the high-pressure water spray!
        if (waterLeakParticles != null)
        {
            waterLeakParticles.Play();
        }

        // 3. Shut off the simulated flow
        iotManager.simulatedFlowRate = 0f;
        Debug.Log("CRITICAL FAILURE: Pipe ruptured! Leaking water!");
    }
}