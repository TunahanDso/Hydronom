# Hydronom Universal Sensor Inventory (Single Source of Truth)

- **Total Sensor Families:** 27 (Navigation: 8, Environmental: 6, Marine/Underwater: 6, Power/Health: 7)
- **Mutually Exclusive Implementation Breakdown:** Driver Implemented = **15**, Simulation Only (No Physical Driver) = **7**, Contract Only = **5** (Sum = 27/27)
- **Verification Counts:** ContractDefined=27, SimulationSupported=19, DriverImplemented=15, ReplayVerified=7, VirtualTransportVerified=15, PhysicalBenchVerified=0, FieldVerified=0

| Sensor ID | Name | Domain | Contract | Sim | Driver | Replay | VirtTx | PhysL4 | FieldL6 |
|---|---|---|---|---|---|---|---|---|---|
| `ahrs` | Attitude & Heading Reference System (AHRS) | Navigation | Yes | Yes | Yes | Yes | Yes | No | No |
| `altimeter` | Barometric / Range Altimeter | Navigation | Yes | Yes | Yes | No | Yes | No | No |
| `barometer` | Barometric Pressure Sensor | Navigation | Yes | No | Yes | No | Yes | No | No |
| `gnss` | GNSS Receiver | Navigation | Yes | Yes | Yes | Yes | Yes | No | No |
| `imu` | Inertial Measurement Unit (IMU) | Navigation | Yes | Yes | Yes | Yes | Yes | No | No |
| `magnetometer` | 3-Axis Magnetometer | Navigation | Yes | Yes | Yes | Yes | Yes | No | No |
| `rtk_gnss` | RTK GNSS Receiver | Navigation | Yes | Yes | Yes | Yes | Yes | No | No |
| `wheel_encoder` | Wheel Quadrature Encoder | Navigation | Yes | Yes | No | No | No | No | No |
| `camera` | Monocular Camera | EnvironmentalPerception | Yes | No | No | No | No | No | No |
| `lidar` | 2D / 1D LiDAR | EnvironmentalPerception | Yes | Yes | Yes | Yes | Yes | No | No |
| `radar` | Marine / mmWave Radar | EnvironmentalPerception | Yes | No | No | No | No | No | No |
| `sonar` | Underwater Sonar / Echosounder | EnvironmentalPerception | Yes | Yes | No | No | No | No | No |
| `stereo_camera` | Stereo Depth Camera | EnvironmentalPerception | Yes | No | No | No | No | No | No |
| `ultrasonic` | Ultrasonic Rangefinder | EnvironmentalPerception | Yes | No | No | No | No | No | No |
| `current_meter` | Water Current Velocity Sensor | MarineAndUnderwater | Yes | Yes | No | No | No | No | No |
| `depth_sensor` | Subsea Depth Sensor | MarineAndUnderwater | Yes | Yes | Yes | No | Yes | No | No |
| `dvl` | Doppler Velocity Log (DVL) | MarineAndUnderwater | Yes | Yes | No | No | No | No | No |
| `pressure_sensor` | Hydrostatic Pressure Sensor | MarineAndUnderwater | Yes | Yes | Yes | No | Yes | No | No |
| `water_ingress` | Hull Water Ingress / Leak Sensor | MarineAndUnderwater | Yes | No | No | No | No | No | No |
| `water_temperature` | Water Temperature Sensor | MarineAndUnderwater | Yes | No | Yes | No | Yes | No | No |
| `bms` | Battery Management System (BMS) | PowerAndSystemHealth | Yes | Yes | No | No | No | No | No |
| `current_sensor` | Shunt Current Monitor | PowerAndSystemHealth | Yes | Yes | Yes | No | Yes | No | No |
| `esc_telemetry` | ESC Telemetry Channel | PowerAndSystemHealth | Yes | Yes | No | No | No | No | No |
| `motor_rpm` | Motor / Thruster RPM Sensor | PowerAndSystemHealth | Yes | Yes | No | No | No | No | No |
| `power_sensor` | Electrical Power Monitor | PowerAndSystemHealth | Yes | Yes | Yes | No | Yes | No | No |
| `temperature_sensor` | System / Board Temperature Sensor | PowerAndSystemHealth | Yes | No | Yes | Yes | Yes | No | No |
| `voltage_sensor` | Bus Voltage Monitor | PowerAndSystemHealth | Yes | Yes | Yes | No | Yes | No | No |
