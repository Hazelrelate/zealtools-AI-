using SelectionAssistant.Core.Windows;
using SelectionAssistant.Infrastructure.Native;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SelectionAssistant.Infrastructure.Selection;

public sealed class InputInjectionException : InvalidOperationException
{
    public InputInjectionException(int nativeError)
        : base("Windows did not accept the complete keyboard input sequence.", new Win32Exception(nativeError))
    {
    }
}

internal interface IInputNativeApi
{
    uint Send(Input[] inputs);
    int GetLastError();
}

internal sealed class InputNativeApi : IInputNativeApi
{
    public unsafe uint Send(Input[] inputs)
    {
        fixed (Input* pointer = inputs)
        {
            return NativeMethods.SendInput((uint)inputs.Length, pointer, Marshal.SizeOf<Input>());
        }
    }

    public int GetLastError() => Marshal.GetLastPInvokeError();
}

public sealed class SendInputKeyboard : IKeyboardInput
{
    private readonly IInputNativeApi _native;

    public SendInputKeyboard()
        : this(new InputNativeApi())
    {
    }

    internal SendInputKeyboard(IInputNativeApi native)
    {
        ArgumentNullException.ThrowIfNull(native);
        _native = native;
    }

    public void SendCopy() => SendChord(NativeMethods.VirtualKeyC);

    public void SendPaste() => SendChord(NativeMethods.VirtualKeyV);

    public void SendRightArrow() => SendComplete([Key(NativeMethods.VirtualKeyRight), Key(NativeMethods.VirtualKeyRight, keyUp: true)]);

    private void SendChord(ushort key)
    {
        var inputs = new[]
        {
            Key(NativeMethods.VirtualKeyControl),
            Key(key),
            Key(key, keyUp: true),
            Key(NativeMethods.VirtualKeyControl, keyUp: true)
        };

        var sent = _native.Send(inputs);
        if (sent == inputs.Length)
        {
            return;
        }

        var error = _native.GetLastError();
        try
        {
            _native.Send([Key(key, keyUp: true), Key(NativeMethods.VirtualKeyControl, keyUp: true)]);
        }
        catch (Exception)
        {
            // Releasing Ctrl is deliberately best-effort after a partial injection.
        }

        throw new InputInjectionException(error);
    }

    private void SendComplete(Input[] inputs)
    {
        if (_native.Send(inputs) != inputs.Length)
        {
            throw new InputInjectionException(_native.GetLastError());
        }
    }

    private static Input Key(ushort virtualKey, bool keyUp = false) => new()
    {
        Type = NativeMethods.InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                VirtualKey = virtualKey,
                Flags = keyUp ? NativeMethods.KeyEventKeyUp : 0
            }
        }
    };
}
