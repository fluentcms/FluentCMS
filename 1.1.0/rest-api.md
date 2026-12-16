# REST API

FluentCMS serves two HTTP APIs, described by the OpenAPI document of the reference host with the Blog sample:

- [The Delivery API](rest/delivery.html), `/api/delivery/v1`: published content, for frontends.
- [The Management API](rest/management.html), `/api/management/v1`: drafts, publishing, schema, media, users and the rest, for the admin and for tools.

The routes of each content type, such as `/api/delivery/v1/article`, are those of the Blog sample; an instance has the routes of its own content types. An instance serves its own document at `/openapi/v1.json` when it is enabled ([OpenAPI and the Scalar UI](host-configuration.md#openapi-and-the-scalar-ui)).
