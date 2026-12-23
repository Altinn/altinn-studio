using System;

namespace Altinn.Studio.Designer.Exceptions.SourceControl;

/// <summary>
/// The remote received a push and refused to change the branch, for example because the branch is protected.
/// </summary>
public class PushRefusedException(string message) : Exception(message);
