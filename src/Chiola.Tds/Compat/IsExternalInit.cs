#if NETSTANDARD2_0
namespace System.Runtime.CompilerServices;

/// <summary>
/// Shim requerido por el compilador para permitir accessors <c>init</c> en netstandard2.0 — el
/// tipo real vive en el BCL a partir de .NET 5, acá alcanza con que el nombre exista.
/// </summary>
internal static class IsExternalInit
{
}
#endif
