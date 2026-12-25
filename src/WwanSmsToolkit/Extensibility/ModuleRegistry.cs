namespace WwanSmsToolkit.Extensibility;

/// <summary>
/// 扩展模块注册表，管理所有已挂载的附加功能模块。
/// </summary>
public class ModuleRegistry
{
    private readonly List<IWwanFeatureModule> _modules = new();

    public IReadOnlyList<IWwanFeatureModule> Modules => _modules;

    public void Register(IWwanFeatureModule module)
    {
        if (_modules.Any(m => m.Id.Equals(module.Id, StringComparison.OrdinalIgnoreCase)))
            return;
        _modules.Add(module);
        _modules.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    public void InitializeAll(IWwanHostContext context)
    {
        foreach (var module in _modules)
        {
            try
            {
                module.Initialize(context);
                context.LogService.Info($"[扩展模块] 已加载: {module.DisplayName} ({module.Id} v{module.Version})");
            }
            catch (Exception ex)
            {
                context.LogService.Error($"[扩展模块] 加载失败 {module.Id}: {ex.Message}");
            }
        }
    }

    public void ShutdownAll()
    {
        foreach (var module in _modules)
        {
            try { module.Shutdown(); } catch { }
        }
    }
}
