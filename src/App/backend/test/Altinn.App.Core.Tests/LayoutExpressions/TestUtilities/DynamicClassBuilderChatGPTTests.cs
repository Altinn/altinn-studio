using System.Text.Json;

namespace Altinn.App.Core.Tests.LayoutExpressions.TestUtilities;

public class DynamicClassBuilderChatGptTests
{
    [Fact]
    public void CreateClassFromJson_ShouldCreateClassWithStringProperty()
    {
        string jsonString = "{\"Name\":\"John Doe\"}";
        JsonDocument jsonDocument = JsonDocument.Parse(jsonString);

        Type dynamicType = DynamicClassBuilder.CreateClassFromJson(jsonDocument);

        Assert.NotNull(dynamicType);
        Assert.NotNull(dynamicType.GetProperty("Name"));
        Assert.Equal(typeof(string), dynamicType.GetProperty("Name")!.PropertyType);

        // Deserialize and assert
        var deserializedObject = JsonSerializer.Deserialize(jsonString, dynamicType);
        var nameProperty = dynamicType.GetProperty("Name")!.GetValue(deserializedObject);
        Assert.Equal("John Doe", nameProperty);
    }

    [Fact]
    public void CreateClassFromJson_ShouldCreateClassWithNumberProperty()
    {
        string jsonString = "{\"Age\":30}";
        JsonDocument jsonDocument = JsonDocument.Parse(jsonString);

        Type dynamicType = DynamicClassBuilder.CreateClassFromJson(jsonDocument);

        Assert.NotNull(dynamicType);
        Assert.NotNull(dynamicType.GetProperty("Age"));
        Assert.Equal(typeof(double?), dynamicType.GetProperty("Age")!.PropertyType);

        // Deserialize and assert
        var deserializedObject = JsonSerializer.Deserialize(jsonString, dynamicType);
        var ageProperty = dynamicType.GetProperty("Age")!.GetValue(deserializedObject);
        Assert.Equal(30.0, ageProperty); // Note: System.Text.Json deserializes numbers as double by default
    }

    [Fact]
    public void CreateClassFromJson_ShouldCreateClassWithBooleanProperty()
    {
        string jsonString = "{\"IsEmployed\":true}";
        JsonDocument jsonDocument = JsonDocument.Parse(jsonString);

        Type dynamicType = DynamicClassBuilder.CreateClassFromJson(jsonDocument);

        Assert.NotNull(dynamicType);
        Assert.NotNull(dynamicType.GetProperty("IsEmployed"));
        Assert.Equal(typeof(bool?), dynamicType.GetProperty("IsEmployed")!.PropertyType);

        // Deserialize and assert
        var deserializedObject = JsonSerializer.Deserialize(jsonString, dynamicType);
        var isEmployedProperty = dynamicType.GetProperty("IsEmployed")!.GetValue(deserializedObject);
        Assert.Equal(true, isEmployedProperty);
    }

    [Fact]
    public void CreateClassFromJson_ShouldCreateClassWithNestedObjectProperty()
    {
        string jsonString = "{\"Address\":{\"Street\":\"123 Main St\",\"City\":\"Anytown\"}}";
        JsonDocument jsonDocument = JsonDocument.Parse(jsonString);

        Type dynamicType = DynamicClassBuilder.CreateClassFromJson(jsonDocument);

        Assert.NotNull(dynamicType);
        Assert.NotNull(dynamicType.GetProperty("Address"));

        Type addressType = dynamicType.GetProperty("Address")!.PropertyType;
        Assert.NotNull(addressType.GetProperty("Street"));
        Assert.Equal(typeof(string), addressType.GetProperty("Street")!.PropertyType);
        Assert.NotNull(addressType.GetProperty("City"));
        Assert.Equal(typeof(string), addressType.GetProperty("City")!.PropertyType);

        // Deserialize and assert
        var deserializedObject = JsonSerializer.Deserialize(jsonString, dynamicType);
        var addressProperty = dynamicType.GetProperty("Address")!.GetValue(deserializedObject);
        var streetProperty = addressType.GetProperty("Street")!.GetValue(addressProperty);
        var cityProperty = addressType.GetProperty("City")!.GetValue(addressProperty);

        Assert.Equal("123 Main St", streetProperty);
        Assert.Equal("Anytown", cityProperty);
    }

    [Fact]
    public void CreateClassFromJson_ShouldCreateClassWithArrayProperty()
    {
        string jsonString = "{\"Numbers\":[1, 2, 3]}";
        JsonDocument jsonDocument = JsonDocument.Parse(jsonString);

        Type dynamicType = DynamicClassBuilder.CreateClassFromJson(jsonDocument);

        Assert.NotNull(dynamicType);
        Assert.NotNull(dynamicType.GetProperty("Numbers"));
        Assert.Equal(typeof(List<double?>), dynamicType.GetProperty("Numbers")!.PropertyType);

        // Deserialize and assert
        var deserializedObject = JsonSerializer.Deserialize(jsonString, dynamicType);
        var numbersProperty = dynamicType.GetProperty("Numbers")!.GetValue(deserializedObject) as List<double?>;

        Assert.NotNull(numbersProperty!);
        Assert.Equivalent(new List<double?> { 1.0, 2.0, 3.0 }, numbersProperty!, strict: true);
    }

    [Fact]
    public void CreateClassFromJson_ShouldCreateClassWithNestedArrayObjectProperty()
    {
        string jsonString =
            "{\"Addresses\":[{\"Street\":\"123 Main St\",\"City\":\"Anytown\"},{\"Street\":\"456 Elm St\",\"City\":\"Othertown\"}]}";
        JsonDocument jsonDocument = JsonDocument.Parse(jsonString);

        Type dynamicType = DynamicClassBuilder.CreateClassFromJson(jsonDocument);

        Assert.NotNull(dynamicType);
        Assert.NotNull(dynamicType.GetProperty("Addresses"));

        Type addressesType = dynamicType.GetProperty("Addresses")!.PropertyType;
        Assert.Equal(typeof(List<>), addressesType.GetGenericTypeDefinition());

        Type addressItemType = addressesType.GetGenericArguments()[0];
        Assert.NotNull(addressItemType.GetProperty("Street"));
        Assert.Equal(typeof(string), addressItemType.GetProperty("Street")!.PropertyType);
        Assert.NotNull(addressItemType.GetProperty("City"));
        Assert.Equal(typeof(string), addressItemType.GetProperty("City")!.PropertyType);

        // Deserialize and assert
        var deserializedObject = JsonSerializer.Deserialize(jsonString, dynamicType);
        var addressesProperty =
            dynamicType.GetProperty("Addresses")!.GetValue(deserializedObject) as IEnumerable<object>;

        // ReSharper disable once PossibleMultipleEnumeration
        Assert.NotNull(addressesProperty);

        // ReSharper disable once PossibleMultipleEnumeration
        foreach (var address in addressesProperty!)
        {
            var streetProperty = addressItemType.GetProperty("Street")!.GetValue(address);
            var cityProperty = addressItemType.GetProperty("City")!.GetValue(address);

            Assert.NotNull(streetProperty);
            Assert.NotNull(cityProperty);
        }
    }
}
