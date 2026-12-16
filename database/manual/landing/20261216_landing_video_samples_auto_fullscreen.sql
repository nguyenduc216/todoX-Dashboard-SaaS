-- TodoX Landing: a video sample's own link (/mau-video/{slug}) opens the video full screen and tries to play it with sound.
-- Additive and idempotent (landing.* only, no Foundation V2 object is touched). Every sample, existing ones included,
-- starts with the option on; untick it in Kho mẫu video to open the link in the normal page.

alter table landing.video_samples
    add column if not exists auto_fullscreen boolean not null default true;
