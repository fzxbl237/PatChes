using Pinnacle21.Validator.Api;
using Pinnacle21.Validator.Api.Model;

namespace Pinnacle21.Validator;

public sealed class ValidatorImpl : IDataValidator
{
    public IValidation Prepare(IEnumerable<SourceOptions> sources, ConfigOptions config, ValidationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(config);
        return new ValidationImpl(sources, config, options);
    }

    public bool SupportsFeature(string feature) => feature switch
    {
        "Delimited" or "DatasetXml" or "SasTransport" or "XmlConfiguration" => true,
        _ => false
    };
}
