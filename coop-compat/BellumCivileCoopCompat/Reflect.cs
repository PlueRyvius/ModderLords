using System;
using System.Linq;
using System.Reflection;

namespace BellumCivileCoopCompat
{
    /// <summary>
    /// Arguments for a Bellum method called by reflection. A newer Bellum may add optional parameters at the end (1.5.9 did to
    /// ResolvePetition and ShouldRefuseCallToArms); C# callers never notice, but a reflective call with fewer arguments throws.
    /// </summary>
    internal static class Reflect
    {
        /// <summary>The given arguments, cut or filled with the method's own defaults to what it takes.</summary>
        public static object[] Args(MethodBase method, params object[] given) =>
            method.GetParameters().Select((p, i) => i < given.Length ? given[i]
                : p.HasDefaultValue ? p.DefaultValue
                : p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null).ToArray();
    }
}
