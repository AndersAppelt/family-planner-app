using Aula.Sync;
using Family.Core;
using KampKlar.Sync;
using Outlook.Client;

namespace Family.Host;

/// <summary>The connectors the family host knows, in the order they are synced and shown.</summary>
public static class FamilyConnectors
{
    public static IConnector[] All(string dataFolder) =>
        [new AulaConnector(dataFolder), new OutlookConnector(dataFolder), new KampKlarConnector(dataFolder)];
}
