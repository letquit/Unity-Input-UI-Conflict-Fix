using UnityEngine;
using UnityEngine.InputSystem;

public class ClickToMove : MonoBehaviour
{
    [SerializeField] private float speed = 5f;
    [SerializeField] private LayerMask groundLayer;

    private DualInputReader inputReader;
    private Camera mainCamera;
    private Vector3 targetPosition;
    private bool isMoving;

    void Start()
    {
        inputReader = GetComponent<DualInputReader>();
        mainCamera = Camera.main;
        inputReader.Attack += OnGroundClick;
    }

    void OnGroundClick()
    {
        if (InputModeController.IsUIMode) return;

        var pointer = Pointer.current;
        if (pointer == null) return;

        var ray = mainCamera.ScreenPointToRay(pointer.position.ReadValue());
        if (Physics.Raycast(ray, out var hit, 100f, groundLayer))
        {
            targetPosition = hit.point;
            targetPosition.y = transform.position.y;
            isMoving = true;
        }
    }

    void Update()
    {
        if (!isMoving) return;

        transform.position = Vector3.MoveTowards(
            transform.position, targetPosition, speed * Time.deltaTime);

        if (Vector3.Distance(transform.position, targetPosition) < 0.05f)
            isMoving = false;
    }

    void OnDestroy()
    {
        if (inputReader != null)
            inputReader.Attack -= OnGroundClick;
    }
}
