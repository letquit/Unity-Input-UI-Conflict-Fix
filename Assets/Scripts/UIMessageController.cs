using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

public class UIMessageController : MonoBehaviour
{
    [SerializeField] private Button button;
    [SerializeField] private TextMeshProUGUI messageText;
    [SerializeField] private float displayDuration = 2f;

    void Start()
    {
        messageText.gameObject.SetActive(false);
        button.onClick.AddListener(ShowMessage);
    }

    void ShowMessage()
    {
        messageText.gameObject.SetActive(true);
        StopAllCoroutines();
        StartCoroutine(HideAfterDelay());
    }

    IEnumerator HideAfterDelay()
    {
        yield return new WaitForSeconds(displayDuration);
        messageText.gameObject.SetActive(false);
    }
}
