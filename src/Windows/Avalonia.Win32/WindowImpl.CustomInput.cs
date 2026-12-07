using Avalonia.Input;
using Avalonia.Input.TextInput;
using Avalonia.Win32.Interop;

namespace Avalonia.Win32;

internal partial class WindowImpl : IWindowInputFeature
{
    public bool CanTakeFocusOnClick { get; set; } = true;

    public ITextInputMethodImpl? TextInputMethod { get; set; }

    public IInputRoot? InputRoot => _owner;
}
