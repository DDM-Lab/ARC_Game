// Generated from schema/scenario.schema.json by schema/build_csharp.py.
// JsonUtility DTOs for the CORA scenario package 2.2. NOT COMPILED in the build environment.
using System;

namespace Cora.Scenario
{
    [Serializable]
    public class ScenarioPackage
    {
        public string schemaVersion;
        public string scenarioId;
        public string title;
        public string heading;
        public string eyebrow;
        public ScenarioPackageEvent @event;
        public ScenarioPackageGenerated generated;
        public ScenarioPackageGrid grid;
        public ScenarioPackageTime time;
        public ScenarioPackageSettings settings;
        public ScenarioPackageLayers[] layers;
        public ScenarioPackageTiles[] tiles;
        public ScenarioPackageRoads[] roads;
        public ScenarioPackageBridges[] bridges;
        public ScenarioPackageCommunities[] communities;
        public ScenarioPackageFacilities[] facilities;
        public ScenarioPackageHistoricalFacilities[] historicalFacilities;
        public ScenarioPackageLandmarks[] landmarks;
        public ScenarioPackageEvents[] events;
        public ScenarioPackageKeepOpen[] keepOpen;
        public ScenarioPackageFlood flood;
        public ScenarioPackageSources[] sources;
        public string[] notes;
    }

    [Serializable]
    public class ScenarioPackageEvent
    {
        public string name;
        public string label;
        public string kind;
    }

    [Serializable]
    public class ScenarioPackageGenerated
    {
        public string at;
        public string pipelineVersion;
        public string osmDataTimestamp;
    }

    [Serializable]
    public class ScenarioPackageGrid
    {
        public int width;
        public int height;
        public double cellMeters;
        public double centerLat;
        public double centerLon;
        public double north;
        public double south;
        public double west;
        public double east;
        public string rowOrder;
        public string colOrder;
        public string tileIndex;
        public string gameAxes;
        public string projection;
    }

    [Serializable]
    public class ScenarioPackageTime
    {
        public string periodStart;
        public string timezone;
        public int stepHours;
        public int stepCount;
        public int gameDays;
        public int roundsPerDay;
        public string day1Date;
        public ScenarioPackageTimeRounds[] rounds;
    }

    [Serializable]
    public class ScenarioPackageTimeRounds
    {
        public int day;
        public int round;
        public int step;
        public string time;
    }

    [Serializable]
    public class ScenarioPackageSettings
    {
        public double vehicleMaxDepthM;
        public string vehicleMaxDepthBasis;
        public double[] depthClassBoundsM;
        public double treeBlockingThresholdPct;
        public string treeBlockingBasis;
        public bool connectedFloodOnly;
        public string[] gameRoadClasses;
    }

    [Serializable]
    public class ScenarioPackageLayers
    {
        public string id;
        public string name;
        public bool available;
        public string provenance;
        public string[] sources;
        public string reason;
        public bool defaultVisible;
        public string[] tileFields;
    }

    [Serializable]
    public class ScenarioPackageTiles
    {
        public int i;
        public int row;
        public int col;
        public int gameX;
        public int gameY;
        public double lat;
        public double lon;
        public double elevationM;
        public string terrain;
        public bool permanentWater;
        public bool riverChannel;
        public double baselineWaterSurfaceM;
        public string reachId;
        public string roadClass;
        public bool gameRoad;
        public string[] bridgeIds;
        public double canopyPct;
        public bool treeBlocking;
        public string communityId;
        public string[] facilityIds;
        public string[] accessPointFor;
    }

    [Serializable]
    public class ScenarioPackageRoads
    {
        public string id;
        public string name;
        public string roadClass;
        public int[] osmWayIds;
        public int tileCount;
    }

    [Serializable]
    public class ScenarioPackageBridges
    {
        public string id;
        public string name;
        public string kind;
        public string roadClass;
        public bool crossesWater;
        public int[] osmWayIds;
        public Cell[] cells;
        public string provenance;
    }

    [Serializable]
    public class Cell
    {
        public int row;
        public int col;
    }

    [Serializable]
    public class ScenarioPackageCommunities
    {
        public string id;
        public string displayName;
        public string placeLabel;
        public string placeLabelBasis;
        public string placeLabelSource;
        public double placeLabelShare;
        public string kind;
        public string geoid;
        public string boundarySource;
        public int population;
        public string populationMethod;
        public string populationSource;
        public string populationPeriod;
        public Cell anchor;
        public Cell accessCell;
        public double accessDistanceTiles;
        public int tileCount;
    }

    [Serializable]
    public class ScenarioPackageFacilities
    {
        public string id;
        public string name;
        public string displayName;
        public string category;
        public string subtype;
        public string coraType;
        public string osmType;
        public int osmId;
        public ScenarioPackageFacilitiesOsmTags[] osmTags;
        public Cell anchor;
        public Cell[] cells;
        public double footprintAreaM2;
        public string footprintBasis;
        public Cell accessCell;
        public double accessDistanceTiles;
        public string[] allowedUses;
        public string[] unverifiedUses;
        public string usesBasis;
        public int capacityPersons;
        public string capacityBasis;
        public string provenance;
        public string[] sources;
        public string historicalRef;
        public string[] historicalRoles;
        public string[] historicalSources;
    }

    [Serializable]
    public class ScenarioPackageFacilitiesOsmTags
    {
        public string key;
        public string value;
    }

    [Serializable]
    public class ScenarioPackageHistoricalFacilities
    {
        public string id;
        public string name;
        public string kind;
        public string[] roles;
        public string[] facts;
        public string[] sources;
        public string verification;
        public string locationCaveat;
        public string resolution;
        public string facilityId;
        public bool inGrid;
        public bool hasLatLon;
        public double lat;
        public double lon;
        public Cell tile;
        public string provenance;
    }

    [Serializable]
    public class ScenarioPackageLandmarks
    {
        public string id;
        public string name;
        public Cell tile;
        public bool hasLatLon;
        public double lat;
        public double lon;
        public string[] sources;
        public string resolution;
    }

    [Serializable]
    public class ScenarioPackageEvents
    {
        public string id;
        public string time;
        public string precision;
        public int step;
        public int gameDay;
        public int gameRound;
        public bool inGameWindow;
        public string kind;
        public string title;
        public string description;
        public string[] audience;
        public string audienceBasis;
        public ScenarioPackageEventsLocation location;
        public ScenarioPackageEventsEffects[] effects;
        public string[] sources;
        public string verification;
        public string note;
        public string provenance;
        public bool enabled;
    }

    [Serializable]
    public class ScenarioPackageEventsLocation
    {
        public string type;
        public string status;
        public string[] facilityIds;
        public string[] bridgeIds;
        public string[] communityIds;
        public string[] roadIds;
        public string[] gaugeIds;
        public Cell[] tiles;
    }

    [Serializable]
    public class ScenarioPackageEventsEffects
    {
        public string target;
        public string attribute;
        public string value;
    }

    [Serializable]
    public class ScenarioPackageKeepOpen
    {
        public string id;
        public string title;
        public string[] roadIds;
        public string[] bridgeIds;
        public Cell[] tiles;
        public string status;
        public double maxDepthM;
        public string basis;
        public string[] sources;
        public string verification;
        public string note;
        public string provenance;
    }

    [Serializable]
    public class ScenarioPackageFlood
    {
        public string model;
        public ScenarioPackageFloodComponents[] components;
        public ScenarioPackageFloodRainfall rainfall;
        public ScenarioPackageFloodReaches[] reaches;
        public ScenarioPackageFloodGauges[] gauges;
        public string encoding;
        public int peakStep;
        public ScenarioPackageFloodFrames[] frames;
        public string calibrationStatus;
        public string[] calibrationLimitations;
    }

    [Serializable]
    public class ScenarioPackageFloodComponents
    {
        public string id;
        public string type;
        public string description;
        public string[] sources;
        public int floodedTilesAtPeak;
        public int peakTiles;
        public double rangeM;
        public string driverKind;
        public double driverTauHours;
        public string driverFitGauge;
        public double driverFitCorrelation;
        public double[] driverSeries;
    }

    [Serializable]
    public class ScenarioPackageFloodRainfall
    {
        public string[] stations;
        public string source;
        public double[] mmPerStep;
        public double totalMm;
    }

    [Serializable]
    public class ScenarioPackageFloodReaches
    {
        public string id;
        public string name;
        public string kind;
        public string source;
        public Cell[] path;
        public double slopeMperKm;
        public string slopeSource;
        public string[] gaugeIds;
        public Cell[] barrierCells;
    }

    [Serializable]
    public class ScenarioPackageFloodGauges
    {
        public string id;
        public string site;
        public string name;
        public string parameter;
        public string valueKind;
        public string reachId;
        public Cell tile;
        public double datumFt;
        public double datumOffsetM;
        public double normalStageFt;
        public double floodStageFt;
        public string[] sources;
        public double[] stageFt;
        public bool[] stageEstimated;
        public ScenarioPackageFloodGaugesRatingPairs[] ratingPairs;
        public int peakStep;
    }

    [Serializable]
    public class ScenarioPackageFloodGaugesRatingPairs
    {
        public int dischargeCfs;
        public double stageFt;
    }

    [Serializable]
    public class ScenarioPackageFloodFrames
    {
        public int step;
        public string time;
        public string[] rows;
        public int floodedTiles;
    }

    [Serializable]
    public class ScenarioPackageSources
    {
        public string id;
        public string type;
        public string title;
        public string publisher;
        public string url;
    }

}