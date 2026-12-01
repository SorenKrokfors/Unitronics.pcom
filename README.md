# Unitronics.pcom
Implements parts of the Unitronics PCOM protocol in .NET Standard 2.0

# History
This library is in production and I have implemented the parts that I have needed, some of the read and write operation classes are implemented but never used. I use MI,XI,XB,MB. It is also possible to read and write to the RTC of the PLC.

# Usage
Create a instance of the CommunicationMessage class,add Read and WriteOperations to the message
when done use GetMessage() to get the byte array to send to the PLC


# PCOMTCPClient
Use th PCOMTcpClient to communicate with the PLC.
use SendAndReceive method to send the byte array to the PLC and get a Byte array to parse the read operations with CommunicationMessage.Parse method. More details in the small example provided.

# NuGet package
From the repository root, run:

```sh
dotnet pack src/PCOMLibrary/Unitronics.csproj --configuration Release
```

The `Unitronics.PCOM` package is written to `src/PCOMLibrary/bin/Release`. To set a release version explicitly, add `-p:PackageVersion=<version>` to the command. Packing does not publish the package.

# Future
* Publish the package on NuGet.org.
* Continue to improve the library to use more memory pools.
