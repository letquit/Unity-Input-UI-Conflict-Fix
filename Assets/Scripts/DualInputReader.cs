using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using static InputSystem_Actions;

/// <summary>
/// 输入读取抽象契约：将具体输入实现与游戏逻辑解耦。
/// 消费者仅依赖此接口，无需知晓底层是键盘、手柄还是触摸板，
/// 也无需感知 UI/Player 的上下文切换细节。
/// </summary>
public interface IInputReader
{
    Vector2 Direction { get; }
    event UnityAction Attack;
    void EnablePlayerActions();
}

/// <summary>
/// 双模输入读取器：同时承载 Player 与 UI 两套 Action Map 的回调，
/// 并作为两者之间的仲裁者管理互斥激活状态。
/// 
/// 💡 双接口实现的架构意义：
/// IPlayerActions 和 IUIActions 由 Input System 代码生成器产出，
/// 包含所有 Action 对应的 OnXxx 回调方法签名。
/// 同一个类实现两个接口，意味着同一实例可同时注册为两套 Map 的回调目标，
/// 避免了创建两个独立监听器带来的状态同步难题。
/// </summary>
public class DualInputReader : MonoBehaviour, IInputReader, IPlayerActions, IUIActions
{
    // ─── 对外暴露的游戏事件 ──────────────────────────────
    public event UnityAction<Vector2> Move = delegate { };
    public event UnityAction<Vector2, bool> Look = delegate { };
    public event UnityAction Attack = delegate { };

    /// <summary>
    /// 设备类型判别工具：区分鼠标与其他指向设备。
    /// Look 事件的第二个参数携带此信息，使相机控制逻辑
    /// 可根据输入源选择不同的灵敏度曲线或反转轴设置。
    /// </summary>
    private static bool IsMouse(InputAction.CallbackContext context) 
        => context.control.device is Mouse;
    
    private InputSystem_Actions inputActions;

    /// <summary>
    /// 轮询式方向读取：适用于需要每帧连续采样的移动逻辑。
    /// 与事件驱动的 Attack/Look 不同，Move 使用 ReadValue 主动拉取，
    /// 因为移动向量是模拟量，其"变化"本身不构成离散事件。
    /// </summary>
    public Vector2 Direction => inputActions.Player.Move.ReadValue<Vector2>();

    // ─── UI 射线检测基础设施 ──────────────────────────────
    // 预分配避免每帧 GC；复用同一 PointerEventData 和结果列表
    private readonly PointerEventData pointerEventData = new PointerEventData(EventSystem.current);
    private readonly List<RaycastResult> raycastResults = new List<RaycastResult>();

    /// <summary>
    /// 手动 UI 遮挡检测：作为 Action Map 互斥之外的第二道防线。
    /// EventSystem.RaycastAll 执行完整的 UI 射线投射，
    /// 返回命中结果数量 > 0 即表示指针下方存在可交互 UI 元素。
    /// 此检测用于处理"Player Map 仍处于激活状态但鼠标悬停在 UI 上"的边缘情况，
    /// 例如 HUD 覆盖层不触发 UI Map 切换但仍需屏蔽点击的场景。
    /// </summary>
    private bool IsPointerOverUI(Vector2 screenPosition)
    {
        pointerEventData.position = screenPosition;
        raycastResults.Clear();
        EventSystem.current.RaycastAll(pointerEventData, raycastResults);
        return raycastResults.Count > 0;
    }

    /// <summary>
    /// 输入系统初始化与绑定入口：
    /// 完成三件事——创建 Actions 实例、注册回调、同步 UI 模块资产引用。
    /// </summary>
    public void EnablePlayerActions()
    {
        if (inputActions == null)
        {
            inputActions = new InputSystem_Actions();
            
            // 将自身注册为两套 Action Map 的回调接收者
            inputActions.Player.SetCallbacks(this);
            inputActions.UI.SetCallbacks(this);
        }
        
        // 默认启用 Player Map，UI Map 初始禁用
        inputActions.Enable();
        inputActions.UI.Disable();
        
        // ─── 关键：同步 InputSystemUIInputModule 的资产引用 ───
        // UI 模块必须使用与游戏逻辑相同的 Actions Asset，
        // 否则 UI 导航/提交等内置行为会绑定到错误的 Action，
        // 导致 UI 无法响应或响应了错误的输入。
        var eventSystem = EventSystem.current;
        if (eventSystem == null)
        {
            Debug.LogWarning("No EventSystem found is scene.");
            return;
        }

        var uiModule = eventSystem.GetComponent<InputSystemUIInputModule>();
        if (uiModule == null)
        {
            Debug.LogWarning("No InputSystemUIInputModel found on EventSystem.");
            return;
        }

        if (uiModule.actionsAsset != inputActions.asset)
        {
            uiModule.actionsAsset = inputActions.asset;
            Debug.Log("Successfully assigned inputActions.asset to InputSystemUIInputModule.");
        }
    }

    private void OnEnable() => EnablePlayerActions();

    // ─── UI 上下文状态机 ──────────────────────────────
    
    /// <summary>
    /// UI 激活状态标志：驱动整个仲裁逻辑的核心布尔值。
    /// true = UI 模式（Player Map 禁用，UI Map 启用）
    /// false = Player 模式（Player Map 启用，UI Map 禁用）
    /// </summary>
    public bool IsUIEngaged { get; private set; }
    
    // UI 模式切换通知事件，供 UI 动画、音效、暂停逻辑等外部系统订阅
    public event UnityAction UIEngaged = delegate { };
    public event UnityAction UIDisengaged = delegate { };

    // 记忆上次选中的 UI 对象，切回 UI 时恢复焦点而非重置到默认项
    private GameObject lastUISelection;
    // 首次进入 UI 时的默认选中对象（如菜单第一项）
    public GameObject firstUISelection;

    /// <summary>
    /// UI 模式切换回调：由 UIEngage Action（通常是 Tab/Start 键）触发。
    /// 
    /// 💡 performed + canceled 双阶段响应：
    /// 仅检查 performed 会导致按键按住期间反复切换。
    /// 加入 canceled 检查确保每次按下-释放周期只触发一次切换。
    /// 
    /// 💡 互斥切换的原子性：
    /// Disable Player ↔ Enable UI 在同一帧内完成，
    /// 不存在两帧之间"两套 Map 同时激活"的中间态，
    /// 从根本上杜绝了"按 Tab 打开菜单的同时角色还在移动"的冲突。
    /// 
    /// 💡 焦点记忆的对称设计：
    /// 进入 UI 时恢复 lastUISelection → 离开 UI 时保存 currentSelectedGameObject。
    /// 这保证了玩家在菜单深层导航后切回游戏再切回菜单时，
    /// 光标停留在上次位置而非跳回第一项，符合用户心智模型。
    /// </summary>
    public void OnUIEngage(InputAction.CallbackContext context)
    {
        if (!context.performed && !context.canceled) return;
        Debug.Log($"UIEngage: {context.control.device.name} - {context.control.name}");
        IsUIEngaged = !IsUIEngaged;

        if (IsUIEngaged)
        {
            // → 切换到 UI 模式
            SetPlayerActionsEnabled(false);
            inputActions.UI.Enable();
            if (lastUISelection == null) lastUISelection = firstUISelection;
            EventSystem.current.SetSelectedGameObject(lastUISelection);
            UIEngaged.Invoke();
        }
        else
        {
            // → 切换到 Player 模式
            inputActions.UI.Disable();
            SetPlayerActionsEnabled(true);
            lastUISelection = EventSystem.current.currentSelectedGameObject;
            EventSystem.current.SetSelectedGameObject(null); // 清除 UI 焦点防止残留高亮
            UIDisengaged.Invoke();
        }
    }

    /// <summary>
    /// Player Action Map 的选择性启用/禁用：
    /// 遍历所有 Player Action 但跳过 UIEngage 本身。
    /// 
    /// 💡 为何不排除式地只 Disable 部分 Action：
    /// UIEngage 必须在 UI 模式下保持激活，否则玩家无法切回游戏。
    /// 这种"全量操作 + 白名单豁免"的模式比逐个列举要禁用的 Action 更安全，
    /// 新增 Player Action 时无需修改此方法即可自动参与互斥。
    /// </summary>
    private void SetPlayerActionsEnabled(bool value)
    {
        var map = inputActions.asset.FindActionMap("Player");

        foreach (var action in map.actions)
        {
            if (action == inputActions.Player.UIEngage) continue;
            
            if (value)
                action.Enable();
            else
                action.Disable();
        }
    }
    
    // ─── Player Action 回调实现 ──────────────────────────────
    
    public void OnMove(InputAction.CallbackContext context)
    {
        if (context.performed || context.canceled)
        {
            Move.Invoke(context.ReadValue<Vector2>());
        }
    }
    
    public void OnLook(InputAction.CallbackContext context)
    {
        if (context.performed || context.canceled)
        {
            Look.Invoke(context.ReadValue<Vector2>(), IsMouse(context));
        }
    }
    
    /// <summary>
    /// 攻击回调：演示双重防护策略的实际应用。
    /// 
    /// 💡 第一层防护（架构级）：
    /// UI 模式下 Player Map 已被禁用，OnAttack 根本不会被调用。
    /// 
    /// 💡 第二层防护（运行时级）：
    /// 即使 Player Map 处于激活状态（如某些 HUD 场景不切换 Map），
    /// IsPointerOverUI 仍能拦截悬停在 UI 元素上的点击。
    /// 两层防护互为补充：架构级处理明确的模式切换，
    /// 运行时级处理重叠区域的边缘情况。
    /// </summary>
    public void OnAttack(InputAction.CallbackContext context)
    {
        if (!context.performed) return;

        var pointer = Pointer.current;
        if (pointer != null && IsPointerOverUI(pointer.position.ReadValue())) return;
        
        Debug.Log($"Attack: {context.control.device.name} - {context.control.name}");
        Attack.Invoke();
    }
    
    // 未使用的 Player Action 回调：接口契约要求实现，空体占位
    public void OnInteract(InputAction.CallbackContext context) { }
    public void OnCrouch(InputAction.CallbackContext context) { }
    public void OnJump(InputAction.CallbackContext context) { }
    public void OnPrevious(InputAction.CallbackContext context) { }
    public void OnNext(InputAction.CallbackContext context) { }
    public void OnSprint(InputAction.CallbackContext context) { }
    
    // ─── UI Action 回调实现 ──────────────────────────────
    // UI 的具体导航/点击逻辑由 InputSystemUIInputModule 内部处理，
    // 此处仅需实现接口契约。若需自定义 UI 行为（如长按加速滚动），
    // 可在对应回调中扩展，不影响默认的 UI 模块功能。
    public void OnNavigate(InputAction.CallbackContext context) { }
    public void OnSubmit(InputAction.CallbackContext context) { }
    public void OnClick(InputAction.CallbackContext context) { }
    public void OnCancel(InputAction.CallbackContext context) { }
    public void OnPoint(InputAction.CallbackContext context) { }
    public void OnRightClick(InputAction.CallbackContext context) { }
    public void OnMiddleClick(InputAction.CallbackContext context) { }
    public void OnScrollWheel(InputAction.CallbackContext context) { }
    public void OnTrackedDevicePosition(InputAction.CallbackContext context) { }
    public void OnTrackedDeviceOrientation(InputAction.CallbackContext context) { }
}