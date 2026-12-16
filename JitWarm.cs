using System.Reflection;
using System.Runtime.CompilerServices;

namespace AreaMap;

/// <summary>Compiles this plugin's methods on a background thread after Initialize, so its first frames do not pay for it.
/// Normal priority: the render thread waits on any method this thread is compiling.</summary>
internal sealed class JitWarm
{
    private volatile bool _stop;

    public static JitWarm Start(Action? first = null)
    {
        var warm = new JitWarm();
        new Thread(() => warm.Run(first)) { IsBackground = true, Name = "AreaMap warm-up" }.Start();
        return warm;
    }

    public void Stop() => _stop = true;

    private void Run(Action? first)
    {
        const BindingFlags all = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        try { first?.Invoke(); }
        catch (Exception)
        {
        }
        try
        {
            foreach (var type in typeof(JitWarm).Assembly.GetTypes())
            {
                if (type.ContainsGenericParameters || typeof(Delegate).IsAssignableFrom(type))
                    continue;
                foreach (var m in type.GetMethods(all))
                    if (!m.IsAbstract && !m.ContainsGenericParameters && (m.Attributes & MethodAttributes.PinvokeImpl) == 0)
                        Prepare(m);
                foreach (var c in type.GetConstructors(BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                    Prepare(c);
                if (_stop)
                    return;
            }
        }
        catch (Exception)
        {
            // Escaping this thread would end the game; a failed warm-up only leaves the compiling to the first frames.
        }
    }

    private void Prepare(MethodBase m)
    {
        if (_stop)
            return;
        try { RuntimeHelpers.PrepareMethod(m.MethodHandle); }
        catch (Exception)
        {
        }
    }
}
