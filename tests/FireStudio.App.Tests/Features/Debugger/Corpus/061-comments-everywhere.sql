-- run: select * from commented(2)
create /* a */ procedure /* b */ commented -- c
  (n /* d */ integer) -- e
returns (r integer) /* f */
as -- g
declare variable x integer; -- h
begin /* i */
  -- j
  x = /* k */ n * /* l */ 2; -- m
  if (x /* n */ > 3) then -- o
    r = /* p */ x; /* q */
  else
    r = 0;
  /* r */ suspend; -- s
end -- t
