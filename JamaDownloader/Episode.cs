using System;

namespace JamaDownloader;

public sealed record Episode(
    string Title,
    string EdHubUrl,
    string Mp3Url,
    DateTimeOffset? PubDate,
    string Duration,
    string Description
);
