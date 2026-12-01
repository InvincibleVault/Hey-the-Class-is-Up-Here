using UnityEngine;
using UnityEngine.InputSystem;

public class Player : MonoBehaviour
{
    public float moveSpeed = 9f;
    public float jumpForce = 18f;  
    public Transform groundCheck;
    public float groundCheckRadius = 0.2f;
    public LayerMask groundLayer;

    private Rigidbody2D rb;
    private bool isGrounded;

    private Animator animator;
    private SpriteRenderer spriteRenderer;

    public InputActionReference moveAction;
    public InputActionReference jumpAction;

    public bool IsNetworkMirror { get; private set; }
    byte currentAnimState;

    void OnEnable()
    {
        if (IsNetworkMirror) return;
        moveAction?.action.Enable();
        jumpAction?.action.Enable();
    }

    void OnDisable()
    {
        moveAction?.action.Disable();
        jumpAction?.action.Disable();
    }

    void Start()
    {
        rb = GetComponent<Rigidbody2D>();
        animator = GetComponent<Animator>();
        spriteRenderer = GetComponent<SpriteRenderer>();
        ApplyMirrorPhysicsMode();
    }

    public void SetNetworkMirror(bool mirror)
    {
        IsNetworkMirror = mirror;
        if (mirror)
        {
            moveAction?.action.Disable();
            jumpAction?.action.Disable();
        }
        else if (isActiveAndEnabled)
        {
            moveAction?.action.Enable();
            jumpAction?.action.Enable();
        }
        ApplyMirrorPhysicsMode();
    }

    void ApplyMirrorPhysicsMode()
    {
        if (rb == null) rb = GetComponent<Rigidbody2D>();
        if (rb == null) return;

        if (IsNetworkMirror)
        {
            rb.linearVelocity = Vector2.zero;
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.simulated = false;
        }
        else
        {
            rb.bodyType = RigidbodyType2D.Dynamic;
            rb.simulated = true;
        }
    }

    public void GetNetworkState(out Vector2 position, out bool flipX, out byte animState)
    {
        position = rb != null ? rb.position : (Vector2)transform.position;
        flipX = spriteRenderer != null && spriteRenderer.flipX;
        animState = currentAnimState;
    }

    public void ApplyNetworkMirrorState(Vector2 position, bool flipX, byte animState)
    {
        if (rb == null) rb = GetComponent<Rigidbody2D>();
        if (spriteRenderer == null) spriteRenderer = GetComponent<SpriteRenderer>();
        if (animator == null) animator = GetComponent<Animator>();

        Vector3 t = transform.position;
        transform.position = new Vector3(position.x, position.y, t.z);
        if (rb != null) rb.position = position;
        if (spriteRenderer != null) spriteRenderer.flipX = flipX;

        currentAnimState = animState;
        PlayAnimByIndex(animState);
    }

    void Update()
    {
        if (IsNetworkMirror) return;

        float moveInput = moveAction.action.ReadValue<float>();
        if (Mathf.Abs(moveInput) < 0.2f) moveInput = 0f;

        rb.linearVelocity = new Vector2(moveInput * moveSpeed, rb.linearVelocity.y);

        if (rb.linearVelocityX != 0)
        {
            if (rb.linearVelocityX > 0)
            {
                spriteRenderer.flipX = false;
            }
            else
            {
                spriteRenderer.flipX = true;
            }
        }

        if (jumpAction.action.WasPressedThisFrame() && isGrounded)
        {
            rb.linearVelocity = new Vector2(rb.linearVelocity.x, jumpForce);
        }

        SetAnimation(moveInput);
    }

    private void FixedUpdate()
    {
        if (IsNetworkMirror) return;
        isGrounded = Physics2D.OverlapCircle(groundCheck.position, groundCheckRadius, groundLayer);
    }

    private void SetAnimation(float moveInput)
    {
        if (isGrounded)
        {
            currentAnimState = moveInput == 0 ? (byte)0 : (byte)1;
        }
        else
        {
            currentAnimState = rb.linearVelocityY > 0 ? (byte)2 : (byte)3;
        }

        PlayAnimByIndex(currentAnimState);
    }

    void PlayAnimByIndex(byte animState)
    {
        if (animator == null) return;
        switch (animState)
        {
            case 0: animator.Play("Player_Idle"); break;
            case 1: animator.Play("Player_Run"); break;
            case 2: animator.Play("Player_Jump"); break;
            case 3: animator.Play("Player_Fall"); break;
        }
    }
}
