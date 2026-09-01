using System.Runtime.CompilerServices;

// The suite builds a request against a fake handler and a response out of a canned exchange, which
// is what lets URI resolution, payload logging and the assertion messages be driven without an
// endpoint to call — without the constructors that take an HttpClient becoming part of the API a
// test author sees.
[assembly: InternalsVisibleTo("Precept.Tests")]
