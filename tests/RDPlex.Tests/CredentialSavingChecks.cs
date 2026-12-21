using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using RDCM;

/// <summary>
/// D2 (TD-04): Windows may remember the sign-in. Before each connection the tab sets AllowCredentialSaving on the control,
/// on unless the DisablePasswordSaving policy applies. RDCM never sees, stores or shows the sign-in. Nothing connects here;
/// the live d2 scenarios check the prompt and the reuse of a saved sign-in.
/// </summary>
internal static class CredentialSavingChecks
{
    public static void RunAll(Action<string, Action> run)
    {
        run("D2 sign-in: Remember me is offered only when DisablePasswordSaving allows it, and a control that keeps it on against the policy stops the connection",
            Decision);
        run("D2 sign-in: AllowCredentialSaving is declared at the vtable slots mstscax's type library gives IMsRdpClientNonScriptable4, and the real control takes it on and off",
            NativeContract);
    }

    private static void Decision()
    {
        Require(EmbeddedRdpControl.CredentialSavingAllowed(SecurityPolicyState.NotConfigured) &&
                EmbeddedRdpControl.CredentialSavingAllowed(SecurityPolicyState.Managed),
            "No policy, or DisablePasswordSaving = 0, allows Remember me.");
        Require(!EmbeddedRdpControl.CredentialSavingAllowed(SecurityPolicyState.Denied) &&
                !EmbeddedRdpControl.CredentialSavingAllowed(SecurityPolicyState.Unknown),
            "DisablePasswordSaving = 1, or a policy that can't be read or conflicts, keeps it off.");
        // The policy as WindowsRdpPolicy reads it: the machine or the user value applies; conflicting ones are Unknown.
        Require(Policy(machine: 1, user: null).PasswordSaving == SecurityPolicyState.Denied &&
                Policy(machine: null, user: 1).PasswordSaving == SecurityPolicyState.Denied &&
                Policy(machine: null, user: null).PasswordSaving == SecurityPolicyState.NotConfigured &&
                Policy(machine: 0, user: 1).PasswordSaving == SecurityPolicyState.Unknown, "Policy read.");

        foreach (var state in Enum.GetValues<SecurityPolicyState>())
        {
            var allowed = EmbeddedRdpControl.CredentialSavingAllowed(state);
            var written = new List<bool>();
            // A refusal to turn it on doesn't stop the connection: the prompt just doesn't offer it.
            EmbeddedRdpControl.ApplyCredentialSaving(state, value => { written.Add(value); return false; }, () => false);
            Require(written.SequenceEqual([allowed]), $"{state}: written once, {allowed}.");
            if (allowed)
            {
                EmbeddedRdpControl.ApplyCredentialSaving(state, _ => true, () => null);
                continue;
            }
            // Off is required: a control that still reports on, or can't say, stops the connection.
            foreach (var reported in new bool?[] { true, null })
            {
                var stopped = false;
                try
                {
                    EmbeddedRdpControl.ApplyCredentialSaving(state, _ => true, () => reported);
                }
                catch (RdpClientException exception)
                {
                    stopped = exception.Message.Contains("remember the sign-in", StringComparison.Ordinal) &&
                              !exception.Message.Contains("password", StringComparison.OrdinalIgnoreCase);
                }
                Require(stopped, $"{state}: a control reporting {reported?.ToString() ?? "nothing"} stops the connection.");
            }
        }

        // Security details say what Windows may do with the sign-in, and RDCM's own promise, for each policy state.
        foreach (var (state, offered) in new[] { (SecurityPolicyState.NotConfigured, true), (SecurityPolicyState.Managed, true),
                     (SecurityPolicyState.Denied, false), (SecurityPolicyState.Unknown, false) })
        {
            var row = SecurityDetails.For(Snapshot(state)).Single(item => item.Name == "Password saving policy").Description;
            Require(row.Contains(offered ? "Windows may offer to remember the sign-in; remove it in Windows Credential Manager."
                                         : "Windows won't offer to remember the sign-in.", StringComparison.Ordinal) &&
                    row.EndsWith("RDPlex does not save passwords.", StringComparison.Ordinal),
                $"{state}: the Security details row reads \"{row}\".");
        }
    }

    private static RdpSessionSnapshot Snapshot(SecurityPolicyState passwordSaving)
    {
        var auth = ServerAuthentication.Evaluate(ServerAuthentication.RequestedMode, 0, 0);
        var native = new NativeSecurityObservation(1, true, new(new(PolicyReadState.NotConfigured), passwordSaving,
            SecurityPolicyState.NotConfigured, SecurityPolicyState.NotConfigured), [], auth);
        return new RdpSessionSnapshot(1, RdpSessionState.Connected, RdpEndReason.None, "Connected", null,
            SessionIdentity.ForQuickConnect(new("d2.example.test", 3389, "")), ServerAuthentication: auth,
            Security: new(Guid.NewGuid(), native, null));
    }

    private static WindowsRdpPolicy Policy(int? machine, int? user) => WindowsRdpPolicy.Read((hive, _, name, max) =>
        name != "DisablePasswordSaving" ? new PolicyDword(PolicyReadState.NotConfigured)
            : PolicyDword.From(hive == Microsoft.Win32.RegistryHive.LocalMachine ? machine : user, max), _ => false);

    private static void NativeContract()
    {
        var declared = typeof(IMsRdpClientNonScriptable5);
        var methods = declared.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                                          System.Reflection.BindingFlags.DeclaredOnly)
            .OrderBy(method => method.MetadataToken).ToArray();
        int Declared(string name) => 3 + Array.IndexOf(methods, declared.GetMethod(name));
        var owner = BaseInterface(declared.GUID, "IMsRdpClientNonScriptable4");
        var slots = FullScreenChecks.TypeLibraryMembers(owner)
            .Where(member => member.Name == "AllowCredentialSaving").ToDictionary(member => member.Kind, member => member.Slot);
        var put = slots.GetValueOrDefault(INVOKEKIND.INVOKE_PROPERTYPUT, -1);
        var get = slots.GetValueOrDefault(INVOKEKIND.INVOKE_PROPERTYGET, -1);
        Require(put == 45 && get == 46 &&
                put == Declared(nameof(IMsRdpClientNonScriptable5.SetAllowCredentialSaving)) &&
                get == Declared(nameof(IMsRdpClientNonScriptable5.GetAllowCredentialSaving)),
            $"put_AllowCredentialSaving and get_AllowCredentialSaving are slots {put} and {get} in the type library, and declared there.");
        Require(declared.GetMethod(nameof(IMsRdpClientNonScriptable5.SetAllowCredentialSaving))!.GetParameters().Single()
                    .GetCustomAttributes(typeof(MarshalAsAttribute), false).Cast<MarshalAsAttribute>().Single().Value == UnmanagedType.VariantBool,
            "The value is passed as a VARIANT_BOOL.");

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            object? control = null;
            try
            {
                // The class RDCM hosts; nothing connects and no server is set.
                control = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("8B918B82-7985-4C24-89DF-C33AD2BBFBCD"), throwOnError: true)!)!;
                Require(!RdpExtendedSettings.GetAllowCredentialSaving(control), "A fresh control doesn't offer it.");
                bool Write(bool value) { RdpExtendedSettings.SetAllowCredentialSaving(control, value); return true; }
                bool? Read() => RdpExtendedSettings.GetAllowCredentialSaving(control);
                EmbeddedRdpControl.ApplyCredentialSaving(SecurityPolicyState.NotConfigured, Write, Read);
                Require(RdpExtendedSettings.GetAllowCredentialSaving(control), "On without a policy.");
                // The same control reused after the policy changed: turned off again before the next connection.
                EmbeddedRdpControl.ApplyCredentialSaving(SecurityPolicyState.Denied, Write, Read);
                Require(!RdpExtendedSettings.GetAllowCredentialSaving(control), "Off under DisablePasswordSaving.");
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                if (control is not null) Marshal.FinalReleaseComObject(control);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException($"D2 native: {failure.Message}", failure);
    }

    /// <summary>The GUID of the named interface that <paramref name="interfaceId"/> inherits from, in mstscax's type library.</summary>
    private static Guid BaseInterface(Guid interfaceId, string name)
    {
        var library = FullScreenChecks.LoadTypeLibEx(Path.Combine(Environment.SystemDirectory, "mstscax.dll"), 2);
        library.GetTypeInfoOfGuid(ref interfaceId, out var info);
        for (var depth = 0; depth < 10; depth++)
        {
            info.GetDocumentation(-1, out var current, out _, out _, out _);
            info.GetTypeAttr(out var pointer);
            Guid guid;
            try { guid = Marshal.PtrToStructure<TYPEATTR>(pointer).guid; }
            finally { info.ReleaseTypeAttr(pointer); }
            if (current == name) return guid;
            info.GetRefTypeOfImplType(0, out var href);
            info.GetRefTypeInfo(href, out info);
        }
        throw new InvalidOperationException($"{name} isn't a base of {interfaceId} in the type library.");
    }

    private static void Require(bool condition, string what)
    {
        if (!condition) throw new InvalidOperationException($"D2 check failed: {what}");
    }
}
