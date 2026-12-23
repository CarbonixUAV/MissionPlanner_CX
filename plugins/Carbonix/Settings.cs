using MissionPlanner.Joystick;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using System;
using System.Collections.Generic;
using System.Drawing;

namespace Carbonix
{
    public class GeneralSettings
    {
        [JsonConverter(typeof(StringEnumConverter))]
        public VelZUnits velz_unit;
        public Color hud_groundcolor1;
        public Color hud_groundcolor2;
        public List<string> fdmap_menu_allow;
        public List<string> fpmap_menu_allow;
        public List<string> fpmap_menu_autowp_allow;
        public List<string> fpmap_menu_maptool_allow;
        public List<string> pilot_locations;
        public List<string> fdmap_baselayer_allow;
        public bool joystick_autoconnect;
        public List<JoystickProfile> joystick_profiles;
        public string weather_api_key;
        public int weather_station_udp_port;
        public int weather_station_log_minutes;
        public bool weather_station_raw_log;

        // GDL 90 ownship output to an electronic flight bag
        public List<string> gdl90_icaos;
        public List<string> gdl90_callsigns;

        public GeneralSettings()
        {
            velz_unit = VelZUnits.meters_per_second;
            
            hud_groundcolor1 = Color.FromArgb(179, 119, 44);
            hud_groundcolor2 = Color.FromArgb(128, 85, 31);

            fdmap_menu_allow = new List<string>()
            {
                "goHereToolStripMenuItem",
                "flyToCoordsToolStripMenuItem",
                "flightPlannerToolStripMenuItem",
            };  
            fpmap_menu_allow = new List<string>()
            {
                "deleteWPToolStripMenuItem",
                "insertWpToolStripMenuItem",
                "loiterToolStripMenuItem",
                "jumpToolStripMenuItem",
                "clearMissionToolStripMenuItem",
                "toolStripSeparator1",
                "autoWPToolStripMenuItem",
                "mapToolToolStripMenuItem",
                "modifyAltToolStripMenuItem",
                "fileLoadSaveToolStripMenuItem",
            };
            fpmap_menu_autowp_allow = new List<string>()
            {
                "createWpCircleToolStripMenuItem",
                "surveyGridToolStripMenuItem",
                "planeGridToolStripMenuItem"
            };
            fpmap_menu_maptool_allow = new List<string>()
            {
                "zoomToToolStripMenuItem",
                "prefetchToolStripMenuItem",
                "prefetchWPPathToolStripMenuItem",
                "kMLOverlayToolStripMenuItem",
                "elevationGraphToolStripMenuItem",
                "editStyleToolStripMenuItem",
                "useLegacyOverlayToolStripMenuItem",
            };
            pilot_locations = new List<string>()
            {
                "Field",
                "ROC1"
            };
            // Short list of base maps offered on the FlightData context menu.
            // Matched on provider type name, since the display names come from
            // localisable resource strings. The full list is still available in
            // the map type dropdown on the Plan screen.
            fdmap_baselayer_allow = new List<string>()
            {
                "GoogleSatelliteMapProvider",
                "GoogleHybridMapProvider",
                "GoogleTerrainMapProvider",
                "EmptyProvider"
            };
            // Only the default for a new install: after that the last setting is kept
            // in Mission Planner's config
            joystick_autoconnect = false;
            // Matched on the controller's USB product string, or the name Windows
            // reports when that can't be read. When more than one is plugged in,
            // auto connect takes the first in this list.
            joystick_profiles = new List<JoystickProfile>()
            {
                new JoystickProfile() { name = "GX12", device = "Radiomaster GX12 Joystick", axes = GroundControllerAxes() },
                new JoystickProfile() { name = "vJoy", device = "vJoy - Virtual Joystick", sim_only = true, axes = VJoyAxes() },
            };
            /*
            It is shockingly difficult to handle this API key the "right way" in
            C#. Getting an environment variable at compile-time is not
            supported. The best way seems to be to put in a placeholder string
            and then have CI do a find/replace in all files.

            We will instead do this the wrong way until it becomes a problem.
            This is a free API key with a simple daily limit, so if it leaks, we
            can simply get a new one and then use this old key as the
            placeholder for the find/replace.
            */
            weather_api_key = "5f88b0183ab94ee68cb15d418c";
            // WeatherFlow Tempest hubs broadcast on this port
            weather_station_udp_port = 50222;
            // How often the station's report goes into the flight log while
            // connected, on top of the copy sent when arming; 0 for only
            // the arming copy
            weather_station_log_minutes = 10;
            // Debug: write every datagram from the station to a file under
            // the tlog folder, created on the first packet
            weather_station_raw_log = false;

            // ICAO addresses live here rather than in {Aircraft}.json because the
            // transponders float between airframes.
            gdl90_icaos = new List<string>()
            {
                "7CFC88",
                "7CFC89",
            };
            gdl90_callsigns = new List<string>()
            {
                "CXRPAS1",
                "CXRPAS2",
            };
        }

        // Ottano/Volanti RC layout: sticks on 1-4, the 3-position mode switch on
        // FLTMODE_CH (8) and the mode switch re-read (RC9_OPTION 96) on 9.
        static List<JoystickAxisMap> GroundControllerAxes()
        {
            return new List<JoystickAxisMap>()
            {
                new JoystickAxisMap() { channel = 1, axis = nameof(joystickaxis.X) },
                new JoystickAxisMap() { channel = 2, axis = nameof(joystickaxis.Y) },
                new JoystickAxisMap() { channel = 3, axis = nameof(joystickaxis.Z) },
                new JoystickAxisMap() { channel = 4, axis = nameof(joystickaxis.Rx) },
                new JoystickAxisMap() { channel = 8, axis = nameof(joystickaxis.Ry) },
                new JoystickAxisMap() { channel = 9, axis = nameof(joystickaxis.Rz) },
            };
        }

        // Sticks only, as modes are changed from the GCS in SITL. Throttle is on Rx
        // because the vJoy feeder starts Rx at its bottom and Z at its middle, so only
        // the throttle needs touching for an engine run-up.
        static List<JoystickAxisMap> VJoyAxes()
        {
            return new List<JoystickAxisMap>()
            {
                new JoystickAxisMap() { channel = 1, axis = nameof(joystickaxis.X) },
                new JoystickAxisMap() { channel = 2, axis = nameof(joystickaxis.Y), reverse = true },
                new JoystickAxisMap() { channel = 3, axis = nameof(joystickaxis.Rx) },
                new JoystickAxisMap() { channel = 4, axis = nameof(joystickaxis.Z) },
            };
        }
    }

    public class AircraftSettings
    {
        public double guidedalt_min;
        public double guidedalt_max;
        public double loitradius_min;
        public double loitradius_max;
        public double loitradius_default;
        public double climbrate_min;
        public double climbrate_max;
        public double min_vtol_altitude;
        public double max_vtol_altitude;
        public double max_descent_grade;
        public double cruise_speed;
        public decimal landing_hold_minutes;
        public double transition_distance;
        public double transition_climb;

        public struct Point
        {
            public double dist;
            public double alt;
        }
        public List<Point> approach_points;
        public List<NumberViewSettings> takeofftab_displays;
        public List<string> pilots;
        public List<string> payloads;
        public bool has_avionics_battery;
        public bool use_joystick;
        public bool has_engine;

        public AircraftSettings(Aircraft aircraft)
        {
            switch(aircraft)
            {
            case Aircraft.Volanti:
                guidedalt_min = -600;
                guidedalt_max = 4500;
                loitradius_min = 120;
                loitradius_max = 3000;
                loitradius_default = 150;
                climbrate_min = 0.5;
                climbrate_max = 3.1;
                min_vtol_altitude = 20;
                max_vtol_altitude = 90;
                max_descent_grade = 0.08;
                cruise_speed = 21.0;
                landing_hold_minutes = 0;
                transition_climb = 0;
                transition_distance = 500;
                has_engine = false;

                approach_points = new List<Point>()
                {
                    new Point() { dist = 400, alt = 40 },
                    new Point() { dist = 550, alt = 50 },
                };

                takeofftab_displays = new List<NumberViewSettings>()
                {
                    new NumberViewSettings() { variable = "esc1_rpm", description = "RPM1", numberformat = "0", charwidth = 5 },
                    new NumberViewSettings() { variable = "esc2_rpm", description = "RPM2", numberformat = "0", charwidth = 5 },
                    new NumberViewSettings() { variable = "esc3_rpm", description = "RPM3", numberformat = "0", charwidth = 5 },
                    new NumberViewSettings() { variable = "esc4_rpm", description = "RPM4", numberformat = "0", charwidth = 5 },
                };

                pilots = new List<string>()
                {
                    "Lachlan Conn",
                    "Dean Tetley",
                    "Sheldon Finn",
                    "Antony Sheehan",
                    "Jeremy Innes",
                    "Kieran Hagerty",
                    "Matt Sturdy",
                    "Yip Huang",
                    "Bob Long",
                    "Kent Hanson",
                    "Matt Stokes"
                };

                payloads = new List<string>()
                {
                    "None",
                    "YellowScan",
                    "CM62",
                    "Nighthawk"
                };

                has_avionics_battery = false;

                use_joystick = true;
                break;
            case Aircraft.Ottano:
                guidedalt_min = -600;
                guidedalt_max = 4500;
                loitradius_min = 150;
                loitradius_max = 3000;
                loitradius_default = 200;
                climbrate_min = 0.5;
                climbrate_max = 4.5;
                min_vtol_altitude = 20;
                max_vtol_altitude = 90;
                max_descent_grade = 0.08;
                cruise_speed = 24.0;
                landing_hold_minutes = 0;
                transition_climb = 0;
                transition_distance = 600;
                has_engine = true;

                approach_points = new List<Point>()
                {
                    new Point() { dist = 560, alt = 40 },
                    new Point() { dist = 700, alt = 50 },
                };

                takeofftab_displays = new List<NumberViewSettings>()
                {
                    new NumberViewSettings() { variable = "efi_rpm", description = "RPM", numberformat = "0", charwidth = 5 },
                    new NumberViewSettings() { variable = "battery_voltage8", description = "Fuel Pressure (kPa)", numberformat = "0", charwidth = 5 },
                    new NumberViewSettings() { variable = "efi_headtemp", description = "CHT1", numberformat = "0", charwidth = 5 },
                    new NumberViewSettings() { variable = "MAV_CHT2", description = "CHT2", numberformat = "0", charwidth = 5 },
                };
                
                pilots = new List<string>()
                {
                    "Lachlan Conn",
                    "Dean Tetley",
                    "Sheldon Finn",
                    "Antony Sheehan",
                    "Jeremy Innes",
                    "Kieran Hagerty",
                    "Matt Sturdy",
                    "Yip Huang",
                    "Bob Long",
                };

                payloads = new List<string>()
                {
                    "None",
                    "VUX-120,iXM-100",
                    "VUX-120-23,iXM-GS120",
                    "2xGS120-FA",
                    "2xGS120-OBL",
                    "P3-Gimbal,iXM-GS120"
                };

                has_avionics_battery = true;

                use_joystick = true;
                break;
            default:
                throw new Exception("Unknown aircraft: " + aircraft.ToString());
            }
        }
    }

    public class JoystickProfile
    {
        // Short name for the main menu
        public string name;
        public string device;
        // Only connects while linked to a SITL. vJoy is always plugged in once its
        // driver is installed, so without this it could take over a real aircraft.
        public bool sim_only;
        // No buttons, on purpose: the controller only ever sends RC
        public List<JoystickAxisMap> axes;
    }

    public class JoystickAxisMap
    {
        // RC channel, from 1
        public int channel;
        // A joystickaxis name. Kept as text so a typo stops only this profile from
        // connecting, rather than failing the whole settings file.
        public string axis;
        public bool reverse;
        public int expo;
    }

    public class NumberViewSettings
    {
        public string variable;
        public string description;
        public string numberformat;
        public int charwidth;
    }

    public enum VelZUnits
    {
        meters_per_second,
        feet_per_minute
    }

    public enum Aircraft
    {
        Volanti,
        Ottano
    }
}                                                                                                                                                  
