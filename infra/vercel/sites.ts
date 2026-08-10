/**
 * The site registry — the data half of this stack.
 *
 * Adding a site should be an edit to this file and nothing else; `index.ts` is
 * a loop over it. Keep the declarations here free of Pulumi resources so the
 * shape of "what is hosted" stays readable without knowing the provider API.
 */

export interface DomainSpec {
  /** Fully-qualified domain, e.g. `design-system.ryankelly.dev`. */
  domain: string;
  /**
   * Set to make this a **branch domain** — Vercel points it at the newest
   * deployment of that branch. Omit for the production domain, which follows
   * the project's production branch.
   *
   * A branch domain maps to exactly one branch. There is no way to make a
   * single custom domain follow "whichever PR deployed last"; per-PR
   * deployments keep their generated `*.vercel.app` URLs.
   */
  gitBranch?: string;
  /** Redirect this domain elsewhere instead of serving it. */
  redirect?: string;
  redirectStatusCode?: number;
}

export interface EnvVarSpec {
  key: string;
  value: string;
  /** Defaults to all three targets. */
  targets?: string[];
}

export interface SiteSpec {
  /**
   * Pulumi resource name. Stable identity — renaming this replaces every
   * resource for the site, which for a domain means a window where it does not
   * resolve. Choose once.
   */
  key: string;

  /** Vercel project name. */
  projectName: string;

  /**
   * How this stack relates to the Vercel project:
   *
   * - `manage` — Pulumi creates and owns it. Only for projects that do not
   *   exist yet; declaring one that already exists will fail on create.
   * - `adopt` — the project already exists and stays owned by whoever made it.
   *   Pulumi looks it up by name and attaches only domains and env vars, so a
   *   `pulumi destroy` can never take the project (or the site) with it.
   *
   * Prefer `adopt` for anything already serving traffic.
   */
  ownership: 'manage' | 'adopt';

  /** `owner/repo`. Required for `manage`, ignored for `adopt`. */
  repo?: string;
  productionBranch?: string;

  /**
   * Subdirectory Vercel treats as the project root. Its `vercel.json` is the
   * one that applies — which is how one repo can back two projects with
   * different builds.
   */
  rootDirectory?: string;

  nodeVersion?: string;
  domains: DomainSpec[];
  environmentVariables?: EnvVarSpec[];

  /** Free-text note surfaced in `pulumi stack output sites`. */
  note?: string;
}

/**
 * Vercel projects and the domains pointed at them.
 *
 * Build settings deliberately are NOT declared here. Vercel reads `vercel.json`
 * from each repo at build time and it overrides project settings, so putting
 * `buildCommand`/`outputDirectory` in both places leaves two sources of truth
 * with a silent winner. This stack owns identity, domains and env; the repos
 * own how they build.
 */
export const SITES: SiteSpec[] = [
  {
    key: 'maze',
    projectName: 'maze',
    ownership: 'adopt',
    // No git repository is linked in Vercel. ProceduralGeneration3DMazes pushes
    // builds with `vercel deploy build/web` from .github/scripts/deploy-vercel.ps1,
    // so there is no branch to build from and this can only ever be `adopt`.
    domains: [
      // Production. The deploy script targets it with `--prod`, deliberately
      // stated rather than inferred from the ref.
      { domain: 'maze.ryankelly.dev' },
      // Declared without `gitBranch`, matching what is live. The bisect flow
      // re-points this with `vercel alias set` (deploy-vercel.ps1, ALIAS_PREVIEW),
      // which retargets the deployment behind the domain — it does not change
      // the project-domain attachment this resource owns, so Pulumi and the
      // workflow are not fighting over the same field.
      { domain: 'preview-maze.ryankelly.dev' },
    ],
    note: 'Godot WebGL maze build. Deployed by workflow dispatch, not by git.',
  },
  {
    key: 'blog',
    projectName: 'my-blog-0j5s',
    ownership: 'adopt',
    // Informational only — `adopt` looks the project up by name and never
    // reconciles these. Recorded because the Vercel project name is generated
    // and says nothing about what it serves.
    repo: 'rtkelly13/blog',
    productionBranch: 'main',
    domains: [
      { domain: 'ryankelly.dev' },
      { domain: 'www.ryankelly.dev', redirect: 'ryankelly.dev', redirectStatusCode: 308 },
      // Preview slots. Each follows one long-lived branch; the schema-migration
      // train rotates work through slot/1..3.
      { domain: 'p1.ryankelly.dev', gitBranch: 'slot/1' },
      { domain: 'p2.ryankelly.dev', gitBranch: 'slot/2' },
      { domain: 'p3.ryankelly.dev', gitBranch: 'slot/3' },
    ],
    note: 'The blog at ryankelly.dev, plus the p1-p3 preview slots.',
  },
];

/**
 * Declared but deliberately not managed yet.
 *
 * `index.ts` loops over `SITES` only, so nothing here can be created by a
 * `pulumi up`. These two projects do not exist in Vercel — unlike everything in
 * `SITES`, applying them would CREATE resources rather than adopt existing
 * ones, so they are kept separate until that is the intended action. Moving an
 * entry into `SITES` is what arms it.
 */
export const PLANNED: SiteSpec[] = [
  {
    key: 'design-system-storybook',
    projectName: 'design-system-storybook',
    ownership: 'manage',
    repo: 'rtkelly13/design-system',
    productionBranch: 'main',
    nodeVersion: '22.x',
    domains: [
      { domain: 'design-system.ryankelly.dev' },
      // Long-lived staging branch. It must exist and have deployed once before
      // this domain resolves — Vercel needs a deployment to point at.
      { domain: 'preview.design-system.ryankelly.dev', gitBranch: 'preview' },
    ],
    environmentVariables: [
      {
        // Composes the blog's Storybook into the sidebar. Baked into the
        // manager bundle at build time, so changing it needs a redeploy.
        key: 'STORYBOOK_REF_BLOG_URL',
        value: 'https://blog-storybook.vercel.app',
      },
    ],
    note: 'Design system Storybook, with the blog Storybook composed in.',
  },
  {
    key: 'blog-storybook',
    projectName: 'blog-storybook',
    ownership: 'manage',
    repo: 'rtkelly13/blog',
    productionBranch: 'main',
    nodeVersion: '22.x',
    // Reads `storybook-site/vercel.json` so the blog's own root `vercel.json`
    // (which deploys the Next.js site) does not apply here.
    //
    // MANUAL STEP: this project also needs "Include source files outside of the
    // Root Directory in the Build Step" ticked in the dashboard — the Storybook
    // build needs the whole repo. The Vercel provider does not expose that flag.
    rootDirectory: 'storybook-site',
    domains: [],
    note: 'Blog Storybook. Served on its generated *.vercel.app URL; composed into the design system.',
  },
];
