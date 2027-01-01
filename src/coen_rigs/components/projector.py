from pydantic import Field
from swc.aeon.schema import BaseSchema

from coen_rigs.core.artefacts import ArtefactPath


class ProjectorLiveView(BaseSchema):
    """Two small copies for a controller's live view: what the projector shows, after mesh mapping and gamma correction
    (CoenRigs.Vision CopyDisplay in ProjectorDisplay, streamed as Projector-Display.video), and the scene before them
    (CopyScene, Projector-Scene.video); view only, never recorded."""

    enabled: bool = Field(default=True, description="False: no copy is taken and neither is streamed.")
    rate: float = Field(default=10, gt=0, le=60, description="Copies of each per second, at most 60.")
    width: int = Field(default=480, ge=1, le=4096, description="Width of each copy, in pixels, shrunk to the display's if wider (never enlarged); the display's height keeps its shape, and the scene's is the one its 270 by 105 degrees give (187 for 480).")


class ProjectorSyncSquare(BaseSchema):
    """Where ProjectorDisplay draws the sync square, over every stimulus, for the photodiode: in the view's degrees
    (azimuth -135 to 135, elevation -22.5 to 82.5) before mesh mapping. White while SyncSquare is true, else black."""

    azimuth: float = Field(examples=[130], description="The square's centre, in degrees of azimuth: its distance from the centre; drawn mirrored on both sides.")
    elevation: float = Field(examples=[-22.5], description="The square's centre, in degrees of elevation.")
    size: float = Field(gt=0, examples=[30], description="The square's width, in degrees; its height too unless height is given.")
    height: float | None = Field(default=None, gt=0, examples=[40], description="The square's height, in degrees; left out, the same as size.")


class Projector(BaseSchema):
    """File-based calibration assets for mesh-mapped projection displays."""

    mesh_path: ArtefactPath = Field(
        examples=["calibration/Projector-Mesh.csv"],
        description="The mesh-mapping interpolation file (CSV), relative to rig.yml's folder. A full path stops the workflow at Start (CoenRigs.Core ResolveRigFile).",
    )
    gamma_path: ArtefactPath = Field(
        examples=["calibration/Projector-Gamma.bmp"],
        description="The gamma lookup-table image (BMP), relative to rig.yml's folder. A full path stops the workflow at Start (CoenRigs.Core ResolveRigFile).",
    )
    sync_square: ProjectorSyncSquare = Field(description="The sync square the photodiode reads, placed on this rig's sensor.")
    live_view: ProjectorLiveView = Field(
        default=ProjectorLiveView(),
        description="The copies of the display and the scene a controller's window shows; left out, on at 10 a second and 480 pixels wide.",
    )
