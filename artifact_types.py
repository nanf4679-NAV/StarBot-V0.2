"""Files that the workbench can collect and preview locally."""

TEXT_SUFFIXES = {'.md', '.txt', '.json', '.csv', '.py', '.js', '.html', '.css', '.ps1', '.sql',
                 '.yaml', '.yml', '.toml', '.xml', '.log'}
IMAGE_TYPES = {'.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg', '.webp': 'image/webp',
               '.gif': 'image/gif', '.bmp': 'image/bmp'}
VIDEO_TYPES = {'.mp4': 'video/mp4', '.webm': 'video/webm', '.mov': 'video/quicktime',
               '.mkv': 'video/x-matroska', '.avi': 'video/x-msvideo', '.wmv': 'video/x-ms-wmv',
               '.m4v': 'video/x-m4v'}
PREVIEW_LIMIT = 6_000_000
VIDEO_PREVIEW_LIMIT = 120_000_000
