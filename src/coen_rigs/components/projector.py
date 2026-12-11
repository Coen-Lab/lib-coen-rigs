from pydantic import Field
from swc.aeon.schema import BaseSchema

from coen_rigs.core.artefacts import ArtefactPath


class ProjectorLiveView(BaseSchema):
    """A small copy of what the projector shows, after mesh mapping and gamma correction, for a controller's live view
    (CoenRigs.Vision CopyDisplay in ProjectorDisplay, streamed as Projector-Display.video); view only, never recorded."""

    enabled: bool = Field(default=True, description="False: no copy is taken and the display is not streamed.")
    rate: float = Field(default=10, gt=0, le=60, description="Copies per second, at most the display's 60 frames per second.")
    width: int = Field(default=480, ge=1, le=4096, description="Width of the copy, in pixels, shrunk to the display's if wider (never enlarged); its height keeps the display's shape.")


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
    live_view: ProjectorLiveView = Field(
        default=ProjectorLiveView(),
        description="The copy of the display a controller's window shows; left out, on at 10 a second and 480 pixels wide.",
    )
