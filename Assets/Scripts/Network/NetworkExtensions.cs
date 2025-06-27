using Platformer.Core;
using Unity.Netcode;

namespace Platformer.Network
{
    public static class NetworkExtensions
    {
        public static bool IsOwnerClient(this Simulation.Event ev, NetworkBehaviour obj)
        {
            return ev.OwnerClientId == obj.OwnerClientId;
        }

        // Add this overload for ulong comparison
        public static bool IsOwnerClient(this Simulation.Event ev, ulong clientId)
        {
            return ev.OwnerClientId == clientId;
        }
    }
}