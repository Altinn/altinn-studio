#nullable enable
using System;

namespace Altinn.Studio.DataModeling.Generation;

/// <summary>
/// A new data model has the C# class of another data type's data model.
/// </summary>
public class ModelWithTheSameBaseTypeAlreadyExists : Exception { }
