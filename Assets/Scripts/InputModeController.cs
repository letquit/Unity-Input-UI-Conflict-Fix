using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;

public class InputModeController : MonoBehaviour
{
    public static bool IsUIMode { get; private set; }

    private InputSystemUIInputModule uiInputModule;

    void Start()
    {
        uiInputModule = FindAnyObjectByType<InputSystemUIInputModule>();
        if (uiInputModule != null)
            uiInputModule.enabled = false;
    }

    void Update()
    {
        if (Keyboard.current == null) return;

        if (Keyboard.current.bKey.wasPressedThisFrame)
        {
            IsUIMode = true;
            if (uiInputModule != null)
                uiInputModule.enabled = true;
        }
        else if (Keyboard.current.bKey.wasReleasedThisFrame)
        {
            IsUIMode = false;
            if (uiInputModule != null)
                uiInputModule.enabled = false;
        }
    }
}
