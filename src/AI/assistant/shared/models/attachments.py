from __future__ import annotations

import mimetypes
import shutil
from base64 import b64decode, b64encode
from pathlib import Path
from uuid import uuid4

from pydantic import BaseModel, ConfigDict, Field, ValidationInfo, field_validator


class AttachmentUpload(BaseModel):
    model_config = ConfigDict(populate_by_name=True)
    name: str
    mime_type: str = Field(alias="mimeType")
    size: int
    data_base64: str = Field(alias="dataBase64")

    @field_validator("data_base64")
    @classmethod
    def _validate_base64(cls, value: str) -> str:
        payload = value.split(",", 1)[-1]
        b64decode(payload.encode(), validate=True)
        return value

    def to_agent_attachment(self, base_dir: Path) -> AgentAttachment:
        base_dir.mkdir(parents=True, exist_ok=True)
        payload = self.data_base64.split(",", 1)[-1]
        data = b64decode(payload.encode())
        safe_name = Path(self.name).name or f"attachment_{uuid4().hex}"
        path = base_dir / safe_name
        counter = 1
        while path.exists():
            path = base_dir / f"{Path(safe_name).stem}_{counter}{Path(safe_name).suffix}"
            counter += 1
        with open(path, "wb") as file:
            file.write(data)
        return AgentAttachment(
            name=path.name,
            mime_type=self.mime_type,
            size=self.size,
            path=path,
            data_base64=payload,
        )


class AgentAttachment(BaseModel):
    model_config = ConfigDict(arbitrary_types_allowed=True)
    name: str
    mime_type: str
    size: int
    path: Path
    data_base64: str | None = None
    azure_file_id: str | None = None

    @field_validator("mime_type")
    @classmethod
    def _resolve_mime_type(cls, value: str, info: ValidationInfo) -> str:
        """Normalize the type the browser sent, and guess it from the name when it sent none.

        A browser uploads an extension it has no type for, such as Markdown on
        Windows, as application/octet-stream.
        """
        mime_type = value.split(";", 1)[0].strip().lower()
        if mime_type in ("", "application/octet-stream"):
            return mimetypes.guess_type(info.data.get("name", ""))[0] or mime_type
        return mime_type

    def read_base64(self) -> str | None:
        """Return base64-encoded file data, reading from disk if necessary."""
        if self.data_base64:
            return self.data_base64
        if self.path and self.path.exists():
            return b64encode(self.path.read_bytes()).decode("ascii")
        return None


def get_session_dir(root: Path, session_id: str) -> Path:
    return root / session_id


def cleanup_session_attachments(root: Path, session_id: str):
    directory = get_session_dir(root, session_id)
    if directory.exists():
        shutil.rmtree(directory)
