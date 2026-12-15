# UniScript

脱离 MonoBehaviour 的脚本系统。逻辑写在普通 C# 类里，挂到 GameObject 上，由一个全局调度器按 Unity 的生命周期推进。

读完这一份就可以开始用。菜单在 **UniScript** 下。

- **Unity**：2022.3+
- **包名**：`org.avalon712.uniscript`
- **仓库**：[https://github.com/Avalon712/UniScript.git](https://github.com/Avalon712/UniScript.git)
- **命名空间**：`UniScript`

进入 Play 后由外部调用 `ScriptSystem.Bootstrap()` 创建调度器，结束时调用 `ScriptSystem.Dispose()`。不需要在场景里放驱动组件。驱动物体被销毁时也会自己 `Dispose`。

---

## 安装

任选一种：

1. Package Manager → **Add package from git URL**，填写 `https://github.com/Avalon712/UniScript.git`。
2. 把仓库下载到本地，**Add package from disk**，选中其中的 `package.json`。
3. 在项目的 `Packages` 下新建目录 `org.avalon712.uniscript@1.0.0`，把仓库内容放进去。

导入完成后菜单里有：

| 菜单 | 什么时候用 |
| --- | --- |
| **Script System** | Play 时列出当前挂了脚本的物体，并在右侧查看、修改脚本 |
| **Script Inspector** | Play 时查看 Hierarchy 里当前选中物体上的脚本 |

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

时间用回调参数。`OnUpdate`、`OnLateUpdate` 用的是这一帧 `Update` 里记下的 `Time.deltaTime`，`OnFixedUpdate` 用 `Time.fixedDeltaTime`。

---

## 关掉不需要的循环

在构造函数里标记。更新循环就不会入队。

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

`MarkNoUseAnyScriptLoop()` 关掉全部用户回调。`OnAwake`、`OnEnable`、`OnStart` 仍会用来推进内部队列，只是你的重写不会被调用。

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

## OnAnimatorMove

`GameScript` 收不到 Unity 的 `OnAnimatorMove`。需要时在添加时打开桥接：

```csharp
go.AddScript<Spinner>(useNativeCallback: true);
```

然后重写 `OnAnimatorMove()`。桥接组件会挂在物体上，并设置 `HideFlags.HideInInspector`，Inspector 里看不到它。

脚本要已经走过 `OnAwake`、`OnEnable`、`OnStart`，并且 `Enabled` 为真，才会收到这次回调。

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

- 调用 `AddScript` 之前要先 `ScriptSystem.Bootstrap()`。编辑模式里调用 `AddScript` 会失败并打错误日志。
- `SetActive` 和 `Destroy` 是 `ScriptExtensions` 上的静态方法，不是扩展方法。写成 `go.SetActive` 走的仍是 Unity 自己的实现。
- 全局只有一个调度器。`Dispose` 会清掉队列，不会再补调每个脚本的 `OnDestroy`。驱动物体被销毁时也会走 `Dispose`。
