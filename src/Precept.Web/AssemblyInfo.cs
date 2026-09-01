using System.Runtime.CompilerServices;

// The suite drives the parts of the module that decide what a session is built from — the storage
// state a context starts from, how a file is named after the session that produced it — without a
// browser having to be launched to reach them, and without those becoming part of the API a test
// author sees.
[assembly: InternalsVisibleTo("Precept.Tests")]
