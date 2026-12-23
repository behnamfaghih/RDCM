using System.Runtime.InteropServices;

namespace RDCM;

/// <summary>
/// IMsRdpExtendedSettings (mstscax.dll): named connection properties. The methods are declared in type library order
/// (put_Property, then get_Property), which is what binds them; their names here don't matter.
/// </summary>
[ComImport]
[Guid("302D8188-0052-4807-806A-362B628F9AC5")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMsRdpExtendedSettings
{
    void SetProperty([MarshalAs(UnmanagedType.BStr)] string name, [In] ref object value);

    object GetProperty([MarshalAs(UnmanagedType.BStr)] string name);
}

/// <summary>
/// IMsRdpClientNonScriptable3 (mstscax.dll), vtable only. ConnectionBarText uses slots 35 and 36,
/// after IUnknown's 3 slots and the 32 inherited and preceding methods (IMsTscNonScriptable 10, IMsRdpClientNonScriptable
/// 2, IMsRdpClientNonScriptable2 2, then 18 of this interface). The placeholders only keep that position and are never
/// called; their names and signatures don't matter.
/// </summary>
[ComImport]
[Guid("B3378D90-0728-45C7-8ED7-B6159FB92219")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMsRdpClientNonScriptable3
{
    void Slot03(); void Slot04(); void Slot05(); void Slot06(); void Slot07(); void Slot08(); void Slot09(); void Slot10();
    void Slot11(); void Slot12(); void Slot13(); void Slot14(); void Slot15(); void Slot16(); void Slot17(); void Slot18();
    void Slot19(); void Slot20(); void Slot21(); void Slot22(); void Slot23(); void Slot24(); void Slot25(); void Slot26();
    void Slot27(); void Slot28(); void Slot29(); void Slot30(); void Slot31(); void Slot32(); void Slot33(); void Slot34();

    /// <summary>put_ConnectionBarText (slot 35).</summary>
    void SetConnectionBarText([MarshalAs(UnmanagedType.BStr)] string text);
    void GetConnectionBarText([MarshalAs(UnmanagedType.BStr)] out string text);
}

/// <summary>
/// IMsRdpClientNonScriptable5 (mstscax.dll), vtable only. UseMultimon uses slots 53 and 54 (FUNCDESC.oVft in the type
/// library; a check reads it), after IUnknown's 3 slots and the 50 inherited methods; AllowCredentialSaving, inherited from
/// IMsRdpClientNonScriptable4, uses slots 45 and 46. As above, the placeholders only keep that position and are never called.
/// </summary>
[ComImport]
[Guid("4F6996D5-D7B1-412C-B0FF-063718566907")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMsRdpClientNonScriptable5
{
    void Slot03(); void Slot04(); void Slot05(); void Slot06(); void Slot07(); void Slot08(); void Slot09(); void Slot10();
    void Slot11(); void Slot12(); void Slot13(); void Slot14(); void Slot15(); void Slot16(); void Slot17(); void Slot18();
    void Slot19(); void Slot20(); void Slot21(); void Slot22(); void Slot23(); void Slot24(); void Slot25(); void Slot26();
    void Slot27(); void Slot28(); void Slot29(); void Slot30(); void Slot31(); void Slot32(); void Slot33(); void Slot34();
    void Slot35(); void Slot36(); void Slot37(); void Slot38(); void Slot39(); void Slot40(); void Slot41(); void Slot42();
    void Slot43(); void Slot44();

    /// <summary>put_AllowCredentialSaving (slot 45, IMsRdpClientNonScriptable4): Windows' sign-in prompt offers "Remember me".</summary>
    void SetAllowCredentialSaving([MarshalAs(UnmanagedType.VariantBool)] bool value);
    void GetAllowCredentialSaving([MarshalAs(UnmanagedType.VariantBool)] out bool value);

    void Slot47(); void Slot48(); void Slot49(); void Slot50();
    void Slot51(); void Slot52();

    /// <summary>put_UseMultimon (slot 53).</summary>
    void SetUseMultimon([MarshalAs(UnmanagedType.VariantBool)] bool value);
    void GetUseMultimon([MarshalAs(UnmanagedType.VariantBool)] out bool value);

    /// <summary>get_RemoteMonitorCount (slot 55).</summary>
    void GetRemoteMonitorCount(out uint count);

    /// <summary>GetRemoteMonitorsBoundingBox (slot 56), in screen coordinates with right and bottom inclusive.</summary>
    void GetRemoteMonitorsBoundingBox(out int left, out int top, out int right, out int bottom);

    /// <summary>get_RemoteMonitorLayoutMatchesLocal (slot 57).</summary>
    void GetRemoteMonitorLayoutMatchesLocal([MarshalAs(UnmanagedType.VariantBool)] out bool matches);
}

/// <summary>Extended properties of the Remote Desktop control that RDCM sets.</summary>
public static class RdpExtendedSettings
{
    /// <summary>
    /// Sets the remote desktop scaling and the device scale factor (both VT_UI4). They can't be changed this way once a
    /// connection has started, so they are set before Connect; a connected session changes them by display updates.
    /// </summary>
    /// <exception cref="InvalidCastException">The control doesn't implement IMsRdpExtendedSettings.</exception>
    /// <exception cref="COMException">The control rejected a value.</exception>
    /// <exception cref="ArgumentException">The control rejected a value (E_INVALIDARG).</exception>
    public static void SetScaleFactors(object control, uint desktopScaleFactor, uint deviceScaleFactor)
    {
        var settings = (IMsRdpExtendedSettings)control;
        object desktop = desktopScaleFactor;
        object device = deviceScaleFactor;
        settings.SetProperty("DesktopScaleFactor", ref desktop);
        settings.SetProperty("DeviceScaleFactor", ref device);
    }

    /// <summary>The text on the full-screen connection bar. Must be set before entering full screen.</summary>
    /// <exception cref="InvalidCastException">The control doesn't implement IMsRdpClientNonScriptable3.</exception>
    /// <exception cref="COMException">The control rejected the value.</exception>
    /// <exception cref="InvalidOperationException">The connection bar did not confirm the requested text.</exception>
    public static void SetConnectionBarText(object control, string text)
    {
        var bar = (IMsRdpClientNonScriptable3)control;
        bar.SetConnectionBarText(text);
        bar.GetConnectionBarText(out var actual);
        ConfirmBarText(text, actual);
    }

    /// <summary>B3: whether full screen covers all monitors. Must be set before connecting.</summary>
    /// <exception cref="InvalidCastException">The control doesn't implement IMsRdpClientNonScriptable5.</exception>
    /// <exception cref="COMException">The control rejected the value.</exception>
    /// <exception cref="InvalidOperationException">The control did not confirm the value.</exception>
    public static void SetUseMultimon(object control, bool value)
    {
        var monitors = (IMsRdpClientNonScriptable5)control;
        monitors.SetUseMultimon(value);
        monitors.GetUseMultimon(out var actual);
        if (actual != value)
        {
            throw new InvalidOperationException("Remote Desktop did not confirm the monitors for full screen.");
        }
    }

    /// <summary>
    /// D2 (TD-04): whether Windows' own sign-in prompt offers to remember the sign-in. Must be set before connecting. RDCM
    /// never sees, stores or removes the saved sign-in; Windows Credential Manager keeps it.
    /// </summary>
    /// <exception cref="InvalidCastException">The control doesn't implement IMsRdpClientNonScriptable5.</exception>
    /// <exception cref="COMException">The control rejected the value.</exception>
    public static void SetAllowCredentialSaving(object control, bool value) =>
        ((IMsRdpClientNonScriptable5)control).SetAllowCredentialSaving(value);

    /// <inheritdoc cref="SetAllowCredentialSaving"/>
    public static bool GetAllowCredentialSaving(object control)
    {
        ((IMsRdpClientNonScriptable5)control).GetAllowCredentialSaving(out var value);
        return value;
    }

    /// <summary>
    /// O1: whether Ctrl+Alt+arrow keys in a windowed session leave it. From Windows 11 22H2 the control sends them to the
    /// remote computer unless this is true; then it keeps them and raises OnFocusReleased, as earlier versions always do.
    /// Write only. Must be set before connecting.
    /// </summary>
    /// <exception cref="InvalidCastException">The control doesn't implement IMsRdpExtendedSettings.</exception>
    /// <exception cref="COMException">The control rejected the value, or is older than the property.</exception>
    /// <exception cref="ArgumentException">The control rejected the value, or is older than the property (E_INVALIDARG).</exception>
    public static void SetAllowAxToContainerEvents(object control, bool value)
    {
        object allowed = value;
        ((IMsRdpExtendedSettings)control).SetProperty("AllowAxToContainerEvents", ref allowed);
    }

    /// <summary>O14: opens Windows' own Connection Information window for the connected session. Write only.</summary>
    /// <exception cref="InvalidCastException">The control doesn't implement IMsRdpExtendedSettings.</exception>
    /// <exception cref="COMException">The control refused, for example because nothing is connected.</exception>
    /// <exception cref="ArgumentException">The control is older than the property (E_INVALIDARG).</exception>
    public static void ShowConnectionInformation(object control)
    {
        object show = true;
        ((IMsRdpExtendedSettings)control).SetProperty("ShowConnectionInformation", ref show);
    }

    internal static void ConfirmBarText(string text, string? actual)
    {
        if (!string.Equals(actual, text, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Remote Desktop did not confirm the connection bar label.");
        }
    }

    internal static bool RestrictToWindow(object control)
    {
        dynamic client = control;
        dynamic advanced = client.AdvancedSettings9;
        // IMsTscAdvancedSettings uses BOOL. S_FALSE can leave the property unchanged.
        advanced.ContainerHandledFullScreen = 1;
        return (int)advanced.ContainerHandledFullScreen != 0 && !(bool)client.FullScreen;
    }

    public static uint GetUInt32(object control, string name) =>
        Convert.ToUInt32(((IMsRdpExtendedSettings)control).GetProperty(name), System.Globalization.CultureInfo.InvariantCulture);
}
