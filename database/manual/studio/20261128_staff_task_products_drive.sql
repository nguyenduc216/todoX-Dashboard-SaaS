-- TodoX: sản phẩm của công việc nhân viên có thể là link Google Drive (2026-11-28), ngoài video trong thư viện.
-- The app stores only canonical Drive links (https://drive.google.com/file/d/<id>/view or
-- https://drive.google.com/drive/folders/<id>); the check constraint allows exactly those besides /media/ files.
--
-- studio.* is TodoX's own schema: only this table's own check constraint is replaced. No Foundation V2 object is touched.

alter table studio.staff_task_products drop constraint if exists ck_staff_task_products_url;
alter table studio.staff_task_products add constraint ck_staff_task_products_url check (
    video_url like '/media/%'
    or video_url ~ '^https://drive\.google\.com/file/d/[A-Za-z0-9_-]{10,}/view$'
    or video_url ~ '^https://drive\.google\.com/drive/folders/[A-Za-z0-9_-]{10,}$'
);
