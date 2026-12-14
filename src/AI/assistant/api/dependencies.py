"""
API dependencies for authentication and authorization
"""

from fastapi import Depends
from fastapi.security import APIKeyHeader

api_key_header = APIKeyHeader(name="X-Api-Key")


async def get_designer_api_key(x_api_key: str = Depends(api_key_header)) -> str:
    """Return the short-lived key that Designer made for the Designer endpoints that the tools call."""
    return x_api_key
