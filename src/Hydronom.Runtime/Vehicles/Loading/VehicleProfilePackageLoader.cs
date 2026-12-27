using System.Text.Json;
using Hydronom.Core.Vehicles;

namespace Hydronom.Runtime.Vehicles.Loading
{
    /// <summary>
    /// Runtime facade delegating vehicle profile package loading and strict schema validation
    /// directly to the single authoritative <see cref="VehicleProfileJsonLoader"/> in Core.
    /// </summary>
    public sealed class VehicleProfilePackageLoader
    {
        private readonly VehicleProfileJsonLoader _coreLoader;

        public VehicleProfilePackageLoader(JsonSerializerOptions? jsonOptions = null)
        {
            _coreLoader = new VehicleProfileJsonLoader(jsonOptions ?? VehicleProfileJsonOptions.Create());
        }

        public VehicleProfilePackage LoadPackage(string packageDirectory) =>
            _coreLoader.LoadPackage(packageDirectory);

        public VehicleProfile LoadProfile(string packageDirectory) =>
            _coreLoader.LoadProfile(packageDirectory);

        public IReadOnlyList<VehicleProfile> LoadProfilesFromRoot(
            string profilesRootDirectory,
            bool failOnInvalid = true) =>
            _coreLoader.LoadProfilesFromRoot(profilesRootDirectory, failOnInvalid);
    }
}
