using Unity.Netcode.Components;
using UnityEngine;

[RequireComponent(typeof(Animator))]
public class OwnerNetworkAnimator : NetworkAnimator
{
    protected override bool OnIsServerAuthoritative() => false;
}