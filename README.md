# UniScript

脱离 MonoBehaviour 的脚本系统。逻辑写在普通 C# 类里，挂到 GameObject 上，由一个全局调度器按 Unity 的生命周期推进。

读完这一份就可以开始用。菜单在 **UniScript** 下。

- **Unity**：2022.3+
- **包名**：`org.avalon712.uniscript`
- **仓库**：[https://github.com/Avalon712/UniScript.git](https://github.com/Avalon712/UniScript.git)
- **命名空间**：`UniScript`

进入 Play 后调度器自动创建，不需要在场景里放驱动组件。

---

## 安装

任选一种：

1. Package Manager → **Add package from git URL**，填写 `https://github.com/Avalon712/UniScript.git`。
2. 把仓库下载到本地，**Add package from disk**，选中其中的 `package.json`。
3. 在项目的 `Packages` 下新建目录 `org.avalon712.uniscript@1.0.0`，把仓库内容放进去。

导入完成后菜单里有：

| 菜单 | 什么时候用 |
| --- | --- |
| **Debuger** | Play 时列出物体、调用顺序，以及 8 条回调队列里的脚本 |
| **Inspector** | Play 时查看 Hierarchy 里当前选中物体上的脚本 |
| **Profiler** | Play 时查看最近 1000 帧的耗时、`deltaTime` 和托管分配 |

`GameScript` 不是组件，不会出现在 Unity 默认 Inspector 里。运行时查看字段用上面两个窗口。

---

## 写一个脚本

继承 `GameScript`，保留一个公有的无参构造函数。`AddScript` 会 `new` 它。

```csharp
using UniScript;
using UnityEngine;

public sealed class Spinner : GameScript
{
    public float speed = 90f;

    protected override void OnUpdate(float deltaTime)
    {
        transform.Rotate(0f, speed * deltaTime, 0f);
    }
}
```

挂到物体上：

```csharp
Spinner spinner = go.AddScript<Spinner>();
```

同一物体可以挂多个同类型脚本。`GetScript<T>()` 返回第一个，`GetOrAddScript<T>()` 没有才添加。

脚本上的 `go` 和 `transform` 由系统赋值，外面只能读。

---

## 激活、关闭、销毁

挂了 `GameScript` 的物体，不要直接调用 `go.SetActive` 或 `Object.Destroy`。调度器看不到这次变化，该停的循环不会停，该销毁的回调也不会来。

```csharp
ScriptExtensions.SetActive(go, false);
ScriptExtensions.Destroy(go);
```

只关这一个脚本时，用它自己的开关：

```csharp
spinner.Enabled = false;
```

`Enabled = false` 会在本帧末尾调用 `OnDisable`，并把脚本移出 `FixedUpdate`、`Update`、`LateUpdate`。再设回 `true` 会重新 `OnEnable`，下一帧恢复循环。

从脚本内部可以：

```csharp
Destroy(otherScript);
Destroy<Spinner>();
DestroyAllScripts();
```

对应的物体扩展是 `DestroyScript`、`DestroyScript<T>`、`DestroyAllScripts`。

---

## 生命周期

只看物体自己的 `activeSelf`，不看父节点。父节点关着、自身 `activeSelf` 仍为真时，`OnAwake` 仍会执行。

| 回调 | 何时 |
| --- | --- |
| `OnCreate` | `AddScript` 当次调用里立刻执行，不管物体是否激活、脚本是否 `Enabled` |
| `OnAwake` | 物体 `activeSelf` 为真之后，该帧末尾 |
| `OnEnable` | 和 `OnAwake` 同一帧末尾。脚本 `Enabled` 为假时会一直等到打开 |
| `OnStart` | `OnEnable` 的下一帧末尾 |
| `OnFixedUpdate` / `OnUpdate` / `OnLateUpdate` | `OnStart` 的下一帧才开始 |
| `OnDisable` | 物体失活或 `Enabled` 变成假的那一帧末尾 |
| `OnDestroy` | 销毁帧的末尾，且只有执行过 `OnAwake` 才会调用 |

`OnAwake` 不看 `Enabled`。脚本一开始就是关掉的，仍会 `OnAwake`，`OnEnable` 等到 `Enabled` 为真。

还没 `OnAwake` 就销毁的脚本，不会收到 `OnDestroy`。

同一帧里，不同物体按第一次 `AddScript` 的先后调用，同一物体上的脚本再按添加先后调用。关掉再打开也会回到这个位置。`OnDisable` 和 `OnDestroy` 相反，先添加的后调用。物体当时没激活时，排在它后面、已经激活的物体不会被堵住。身上的脚本全部移除后再次添加，这个物体会排到最后。

时间用回调参数。`OnUpdate`、`OnLateUpdate` 用的是这一帧 `Update` 里记下的 `Time.deltaTime`，`OnFixedUpdate` 用 `Time.fixedDeltaTime`。

---

## 关掉不需要的循环

在构造函数里标记。被标记的生命周期不会进入回调队列。

```csharp
public sealed class Once : GameScript
{
    public Once()
    {
        MarkNoUsingScriptLoop(EScriptLifeCycle.OnUpdate);
        MarkNoUsingScriptLoop(EScriptLifeCycle.OnFixedUpdate);
    }
}
```

`MarkNoUseAnyScriptLoop()` 关掉全部用户回调。`OnAwake`、`OnEnable`、`OnStart` 仍按原来的帧推进到下一阶段，只是不会调用你的重写。`OnDestroy` 仍会在销毁帧清掉宿主引用。

---

## 同物体上的消息

`BroadcastMessage` 发给当前物体上除自己以外的全部 `GameScript`。`SendMessage<T>()` 只发给指定类型。

```csharp
protected override void OnReceiveMessage(GameScript sender, object message)
{
}

protected void Notify()
{
    SendMessage<Spinner>("spin");
}
```

---

## Unity 原生回调

原生回调要主动 `AddNativeCallback`。加在 `GameObject` 上时，这个物体上的全部 `GameScript` 都能收到，并在各脚本的 `nativeMask` 里记下高位。加在某个 `GameScript` 上时，只更新这个脚本的 `nativeMask`，只有这个脚本能收到。只要对物体调用过一次 `AddNativeCallback`，就会覆盖之前加在单个脚本上的记录。之后再挂上的脚本会先看同物体已有脚本的高位，高位已经立上时按物体上的添加结果接收。

`OnApplicationFocus` 和 `OnApplicationQuit` 仍由调度器订阅 Unity 事件，但只有 `nativeMask` 里记了对应回调的脚本才会收到。这两个不挂组件。

`OnTransformParentChanged` 在物体的直接或间接父级变化时触发。`OnTransformChildrenChanged` 在物体的子物体列表变化时触发。这两个会挂隐藏组件，不要求额外组件。

已经加过的组件不会重复挂。

```csharp
go.AddNativeCallback(EUnityNativeCallback.OnAnimatorMove);
spinner.AddNativeCallback(EUnityNativeCallback.OnApplicationFocus);
```

`OnAnimatorMove`、`OnAnimatorIK` 要求物体上有 `Animator`，触发器和碰撞回调要求有 `Collider`。缺少组件时不会添加，并输出警告。然后重写同名虚方法，例如 `OnAnimatorMove()`、`OnAnimatorIK(int layerIndex)`、`OnTriggerEnter(Collider other)`、`OnCollisionEnter(Collision collision)`、`OnApplicationFocus(bool hasFocus)`、`OnApplicationQuit()`、`OnTransformParentChanged()`、`OnTransformChildrenChanged()`。

桥接组件设置了 `HideFlags.HideInInspector`，Inspector 里看不到它。Debuger 窗口的 Order 页会列出这个物体上已添加的 `EUnityNativeCallback`。

脚本要已经走过 `OnAwake`、`OnEnable`、`OnStart`，并且 `Enabled` 为真，才会收到这些回调。

---

## 性能统计

菜单 **UniScript / Profiler** 只在 Play 时采集。项目需要定义 `SCRIPT_ENABLE_PROFILER`。没有这个宏时，窗口不必进入 Play 也会提示，并提供按钮把它写进当前 Build Target 的 Player Settings。没有这个宏时，采样和注册不会进入编译结果。

最多记录 10000 帧，满了之后丢掉最早的帧。记录帧数可以在窗口顶部改，默认 10000，范围 120 到 10000。顶部柱状图只显示其中一段，可见帧数用滑动条控制，最少 50，最多 1000，默认 120。记录的帧多于当前可见数量时，图下方会出现滚动条，可以查看不在当前显示区域里的帧。选中某一帧后，下方一直显示这一帧，直到它被挤出记录。工具栏中间是暂停、继续和逐帧。Clear 会清空已经记下的全部帧。每帧记录 `ScriptSystem` 耗时和该帧 `deltaTime`。柱状图只画 `deltaTime`，`ScriptSystem` 耗时显示在顶部数字里，同时给出它占 `deltaTime` 的比例。参考时间默认 8ms。选中一帧后，下面按本帧回调顺序列出各阶段，展开后可以看到每个脚本的耗时，以及这次回调在当前线程上的托管分配。

---

## 自定义字段绘制

运行时检查器默认按 Unity 的序列化规则画字段。要换成自己的画法，做一个特性，再做一个绘制器。

特性放在运行时程序集，标在字段或属性上：

```csharp
using System;
using UniScript;

[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class MetersAttribute : MyCustomDrawerAttribute
{
}
```

绘制器放在编辑器程序集，继承 `UniScript.Editor.MyCustomPropertyDrawer`。`OnGUI` 返回 `true` 时，检查器会把改过的 `value` 写回去。

```csharp
using System;
using UniScript.Editor;
using UnityEditor;
using UnityEngine;

public sealed class MetersDrawer : MyCustomPropertyDrawer
{
    public override Type AttributeType => typeof(MetersAttribute);

    public override bool OnGUI(GUIContent label, ref object value, string path)
    {
        float meters = value is float number ? number : 0f;
        EditorGUI.BeginChangeCheck();
        meters = EditorGUILayout.FloatField(label, meters);
        if (!EditorGUI.EndChangeCheck())
            return false;
        value = meters;
        return true;
    }
}
```

`go`、`transform` 和生命周期掩码不会进面板。

---

## 注意

- 调度器在进入 Play、场景加载前就建好了。编辑模式里调用 `AddScript` 会失败并打错误日志。
- `SetActive` 和 `Destroy` 是 `ScriptExtensions` 上的静态方法，不是扩展方法。写成 `go.SetActive` 走的仍是 Unity 自己的实现。
- 全局只有一个调度器。退出 Play 时它会清掉队列，不会再补调每个脚本的 `OnDestroy`。
