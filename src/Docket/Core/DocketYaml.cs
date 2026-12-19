using YamlDotNet.Serialization;

namespace Docket.Core;

/// <summary>
/// The YAML context for frontmatter, generated at build time, so the tool runs ahead-of-time compiled: reflection is not
/// available there. Frontmatter reads as untyped maps, lists and scalars, so no type is registered.
/// </summary>
[YamlStaticContext]
[YamlSerializable(typeof(object))]
public partial class DocketYaml : StaticContext
{
}
