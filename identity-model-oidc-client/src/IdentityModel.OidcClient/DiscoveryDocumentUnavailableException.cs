// Copyright (c) Duende Software. All rights reserved.
// Licensed under the Apache License, Version 2.0. See LICENSE in the project root for license information.

namespace Duende.IdentityModel.OidcClient;

// The discovery document could not be retrieved (network error or HTTP error status), as opposed to a document that was retrieved but is invalid.
internal sealed class DiscoveryDocumentUnavailableException(string message, Exception innerException)
    : InvalidOperationException(message, innerException);
