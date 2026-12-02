# PCOM authentication add-on
Copy Security/ and lib/ into PCOMLibrary. Add to its csproj:

```xml
<ItemGroup>
  <Reference Include="Unitronics.ComDriver.Security">
    <HintPath>lib/Unitronics.ComDriver.Security.dll</HintPath>
    <Private>true</Private>
  </Reference>
</ItemGroup>
```

After connecting, before polling:
```csharp
using Unitronics.PCOM.Security;
// client is your existing PcomTcpClient, already connected
var auth = new PcomAuthenticator(client.SendAndReceive, new UnitronicsPasswordEncryption());
await auth.AuthenticateAsync(password);
```
Use SendAndReceive (Ethernet framed), not SendAndReceiveAscii. Unit ID 0 as in vendor Channel.cs. No concurrent requests during authentication. On any failure close the socket; authenticate again on each new connection. Existing transport controls timeout/cancellation. Do not log authentication frames in production; existing client logs raw frames. For legacy devices that cannot read SB307, explicitly choose the old connection path; errors are not silently ignored. For an optional dependency, put the adapter and DLL reference in the consuming project instead. Vendor DLL redistribution license not verified. No .NET SDK or PLC available for compilation or integration testing.
