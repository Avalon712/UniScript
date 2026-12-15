using System;

namespace UniScript
{
    /// <summary>
    /// 自定义检查器绘制特性的基类。具体特性标在字段或属性上，由对应的绘制器负责显示。
    /// </summary>
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    public abstract class MyCustomDrawerAttribute : Attribute
    {
    }
}