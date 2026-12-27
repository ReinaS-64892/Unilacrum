// SPDX-License-Identifier: AGPL-3.0-or-later
// Existing consumers may reference these public protobuf types through Unilacrum.Yaml.
using System.Runtime.CompilerServices;
using Unilacrum.Yaml.Wire;

[assembly: TypeForwardedTo(typeof(YamlReflection))]
[assembly: TypeForwardedTo(typeof(YamlFile))]
[assembly: TypeForwardedTo(typeof(Document))]
[assembly: TypeForwardedTo(typeof(Node))]
