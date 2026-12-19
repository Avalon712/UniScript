namespace UniScript
{
    /// <summary>
    /// 单个脚本在某个回调阶段里的一次调用。
    /// </summary>
    public sealed class ScriptSystemScriptSample
    {
        public string TypeName;
        public string ObjectName;
        public int HostOrder;
        public int ScriptOrder;
        public int InvokeIndex;
        public double ElapsedMs;
        public long AllocatedBytes;
    }
}
