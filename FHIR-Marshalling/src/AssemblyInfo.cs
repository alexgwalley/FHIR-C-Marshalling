using System.Runtime.CompilerServices;

// the tests time the native step on its own (without turning the result into Firely objects)
[assembly: InternalsVisibleTo("MarshallingTests")]
