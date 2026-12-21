namespace Rig.Core.Storage;

/// <summary>Whether this machine is a person's workstation or the software factory. Unset when <c>role</c> is missing or not one of those two words.</summary>
public enum MachineRole
{
    /// <summary><c>role</c> is absent, blank, or not <c>personal</c> or <c>factory</c>.</summary>
    Unset,

    /// <summary>A person's machine. GitHub stays the <c>gh</c> login. Factory tokens are not minted here.</summary>
    Personal,

    /// <summary>The software factory. GitHub calls use the installation token.</summary>
    Factory,
}
