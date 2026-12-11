// The list of published versions sits at the root of the site, two levels above this file: <root>/<version>/public/main.js.
export default {
  versions: new URL('../../versions.json', import.meta.url).href,
  iconLinks: [
    {
      icon: 'github',
      href: 'https://github.com/fluentcms/FluentCMS',
      title: 'GitHub'
    }
  ]
}
