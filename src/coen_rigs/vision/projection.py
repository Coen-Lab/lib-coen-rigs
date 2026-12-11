from pydantic import Field

import coen_rigs.core.base as data_types
from coen_rigs.core.artefacts import ArtefactPath
from coen_rigs.core.calibration import Calibration


class MeshMap(Calibration):
    """A projection mesh map, stored as the CSV BonVision loads beside this descriptor."""

    azimuth_resolution: data_types.Int = Field(gt=0, description="Number of mesh points in azimuth.")
    elevation_resolution: data_types.Int = Field(gt=0, description="Number of mesh points in elevation.")
    mesh_path: ArtefactPath = Field(description="Relative path of the mesh CSV that BonVision loads.")

