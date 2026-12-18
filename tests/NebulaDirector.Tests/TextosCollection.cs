// SPDX-License-Identifier: GPL-3.0-or-later
namespace NebulaDirector.Tests;

/// <summary>Textos es estado global estático (idioma). Las pruebas que lo cambian corren solas, sin otras en paralelo.</summary>
[CollectionDefinition("Textos", DisableParallelization = true)]
public sealed class TextosCollection { }
